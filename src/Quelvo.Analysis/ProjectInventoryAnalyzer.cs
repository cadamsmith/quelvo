using System.Xml.Linq;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>Finds solutions and projects, and classifies each project as old-style or SDK-style.</summary>
public sealed class ProjectInventoryAnalyzer : IAnalyzer
{
    public string Name => "project-inventory";

    public void Analyze(AnalysisContext context)
    {
        context.Solutions.AddRange(
            context.EnumerateFiles(context.RootPath, "*.sln")
                .Concat(context.EnumerateFiles(context.RootPath, "*.slnx"))
                .Select(context.Relative)
                .Order(StringComparer.Ordinal));

        var projectFiles = context.EnumerateFiles(context.RootPath, "*.csproj")
            .Concat(context.EnumerateFiles(context.RootPath, "*.vbproj"))
            .Order(StringComparer.Ordinal);

        foreach (var file in projectFiles)
        {
            var (project, comReferences) = ReadProject(context, file);
            context.Projects.Add(project);

            // The .NET SDK's MSBuild has no ResolveComReference task: dotnet build stops with MSB4803 (ADR 0138).
            if (comReferences.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV0004", Severity.High, "COM references → dotnet build stops with MSB4803",
                    $"{comReferences.Count} <COMReference> item(s). The .NET SDK's MSBuild cannot resolve them, so dotnet build "
                    + "fails. Generate the interop assembly once with tlbimp on Windows (or use the vendor's interop package) "
                    + "and reference that, or build with Visual Studio's MSBuild. The component still runs on Windows only (QV2019).",
                    project.Path, comReferences[0], comReferences.Count));
            }

            // Already on modern .NET, but behind the target: an upgrade, not a Framework migration.
            var behind = project.TargetFrameworks.Where(IsModernBelowTarget).ToList();
            if (behind.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV0002", Severity.Low, $"Already on modern .NET → upgrade to {TargetFramework}",
                    $"Targets {string.Join(", ", behind)}. This is a version upgrade, not a .NET Framework migration; most rules here do not apply.",
                    project.Path, behind[0]));
            }
        }

        // MSBuild refuses a reference cycle; the plan still orders these projects, but says so (ADR 0073).
        foreach (var cycle in ProjectOrder.Cycles(context.Projects))
        {
            context.Findings.Add(new Finding(
                "QV0003", Severity.Medium, "Project reference cycle",
                $"These projects reference each other in a cycle: {string.Join(", ", cycle.Select(p => p.Name))}. "
                + "The build fails until the cycle is broken; the migration plan takes them in path order.",
                cycle[0].Path));
        }
    }

    private const string TargetFramework = "net10.0";
    private const int TargetMajor = 10;

    /// <summary>True for net5.0 and later TFMs below the target (net6.0, net8.0-windows), false for net48 or netstandard2.0.</summary>
    private static bool IsModernBelowTarget(string tfm)
    {
        if (!tfm.StartsWith("net", StringComparison.OrdinalIgnoreCase) || !tfm.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        var major = tfm[3..tfm.IndexOf('.', StringComparison.Ordinal)];
        return int.TryParse(major, out var value) && value is >= 5 and < TargetMajor;
    }

    /// <summary>The project, and the <c>Include</c> of each <c>&lt;COMReference&gt;</c> in it, in file order.</summary>
    private static (ProjectInfo Project, IReadOnlyList<string> ComReferences) ReadProject(AnalysisContext context, string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var language = Path.GetExtension(file).Equals(".vbproj", StringComparison.OrdinalIgnoreCase) ? "VB.NET" : "C#";
        var relative = context.Relative(file);

        XElement root;
        try
        {
            root = XDocument.Load(file).Root ?? throw new System.Xml.XmlException("Empty project file.");
        }
        catch (System.Xml.XmlException ex)
        {
            context.Findings.Add(new Finding(
                "QV0001", Severity.Info, "Unreadable project file", ex.Message, relative));
            return (new ProjectInfo(name, relative, language, ProjectFormat.Unknown, [], []), []);
        }

        // Old-style projects use the MSBuild 2003 namespace; match on local names so both shapes work.
        var elements = root.Descendants().ToList();
        var isSdk = root.Attribute("Sdk") is not null
            || elements.Any(e => e.Name.LocalName == "Sdk"
                                 || (e.Name.LocalName == "Import" && e.Attribute("Sdk") is not null));

        string? Value(string localName) =>
            elements.FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();

        var frameworks = new List<string>();
        if (Value("TargetFrameworks") is { Length: > 0 } multi)
        {
            frameworks.AddRange(multi.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        else if (Value("TargetFramework") is { Length: > 0 } single)
        {
            frameworks.Add(single);
        }
        else if (Value("TargetFrameworkVersion") is { Length: > 0 } legacy)
        {
            frameworks.Add(legacy);
        }

        var packages = elements
            .Where(e => e.Name.LocalName == "PackageReference" && e.Attribute("Include") is not null)
            .Select(e => new PackageInfo(
                e.Attribute("Include")!.Value,
                e.Attribute("Version")?.Value ?? Child(e, "Version") ?? "",
                "PackageReference"))
            .ToList();

        var references = elements
            .Where(e => e.Name.LocalName == "ProjectReference" && e.Attribute("Include") is { Value.Length: > 0 })
            .Select(e => ResolveReference(context, file, e.Attribute("Include")!.Value.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var comReferences = elements
            .Where(e => e.Name.LocalName == "COMReference")
            .Select(e => e.Attribute("Include")?.Value.Trim() ?? "")
            .ToList();

        return (new ProjectInfo(
            name, relative, language, isSdk ? ProjectFormat.SdkStyle : ProjectFormat.OldStyle, frameworks, packages)
        {
            ProjectReferences = references,
        }, comReferences);
    }

    /// <summary>
    /// A reference's path relative to the scanned root, with forward slashes. Legacy projects write it with
    /// backslashes. One that uses an MSBuild property ($(SolutionDir)) cannot be resolved here and is kept as written.
    /// </summary>
    private static string ResolveReference(AnalysisContext context, string projectFile, string include)
    {
        var normalized = include.Replace('\\', '/');
        if (normalized.Contains("$(", StringComparison.Ordinal))
        {
            return normalized;
        }

        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectFile)!, normalized.Replace('/', Path.DirectorySeparatorChar)));
        return context.Relative(full);
    }

    private static string? Child(XElement element, string localName) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();
}
