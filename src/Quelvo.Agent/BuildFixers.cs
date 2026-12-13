using System.Text.RegularExpressions;
using Quelvo.Core;

namespace Quelvo.Agent;

/// <summary>What a fixer changed: new texts for some project files, and one <see cref="BuildFix"/> per change.</summary>
public sealed record BuildFixerOutput(IReadOnlyDictionary<string, string> Changed, IReadOnlyList<BuildFix> Fixes)
{
    public static BuildFixerOutput None { get; } = new(new Dictionary<string, string>(), []);
}

/// <summary>
/// A deterministic fix for build errors that only the build can reveal (ADR 0146). Same rules as a codemod: pure (project
/// texts and errors in, changed texts out), idempotent, and it leaves formatting it does not need to touch. A fix a codemod
/// could make from the source alone belongs in a codemod instead.
/// </summary>
public interface IBuildFixer
{
    string Name { get; }

    /// <param name="projects">Every project file of the app, by path relative to the app folder with forward slashes.</param>
    /// <param name="errors">The last build's distinct errors.</param>
    BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors);
}

public static class BuildFixers
{
    /// <summary>The fixers the loop runs, in order.</summary>
    public static IReadOnlyList<IBuildFixer> Default { get; } =
        [new PackageDowngradeFixer(), new MissingVersionFixer(), new FrameworkProvidedPackageFixer(), new ForwardedTypePackageFixer()];

    /// <summary>The solution fixers the loop runs, in order, before the project fixers (ADR 0200).</summary>
    public static IReadOnlyList<ISolutionFixer> Solution { get; } = [new MissingProjectFixer()];
}

/// <summary>
/// CS1069, "The type name 'T' could not be found in the namespace 'N'. This type has been forwarded to assembly 'A, ...'":
/// a type that .NET Framework had built in and .NET 10 ships as a package (ADR 0157). Adds the package to the project the
/// error names, as the compiler's message asks, when <c>A</c> is a package this fixer knows. An assembly it doesn't know is
/// left for a person.
/// </summary>
public sealed partial class ForwardedTypePackageFixer : IBuildFixer
{
    /// <summary>
    /// Forwarded assembly to the package of the same name and the version to pin. The runtime packages take the release
    /// the codemods pin (10.0.16). Each entry is here because a real run stopped on it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Packages { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        // UC Davis Purchasing (SqlConnection) and synthetic-webforms (SqlParameter). The last System.Data.SqlClient release;
        // moving to Microsoft.Data.SqlClient changes namespaces in code, which is not a build fix.
        ["System.Data.SqlClient"] = "4.9.1",
        // SmartStoreNET: settings classes (ApplicationSettingsBase and its attributes).
        ["System.Configuration.ConfigurationManager"] = "10.0.16",
        // SmartStoreNET: SyndicationFeed and SyndicationItem.
        ["System.ServiceModel.Syndication"] = "10.0.16",
        // SmartStoreNET: AspNetHostingPermissionLevel.
        ["System.Security.Permissions"] = "10.0.16",
        // BlogEngine.NET: CodeExpression, in its Web Forms expression builders.
        ["System.CodeDom"] = "10.0.16",
        // BlogEngine.NET: Bitmap, Image and ImageFormat. Supported on Windows only since .NET 6 (ADR 0172).
        ["System.Drawing.Common"] = "10.0.16",
    };

    /// <summary>Packages that compile everywhere but throw <c>PlatformNotSupportedException</c> off Windows: their fix says so.</summary>
    private static readonly HashSet<string> WindowsOnly = new(StringComparer.OrdinalIgnoreCase) { "System.Drawing.Common" };

    public string Name => "forwarded-type-package";

    [GeneratedRegex(@"This type has been forwarded to assembly '(?<assembly>[^,']+)")]
    private static partial Regex Forwarded();

    public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors)
    {
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixes = new List<BuildFix>();
        foreach (var error in errors.Where(e => e.Code == "CS1069"))
        {
            var match = Forwarded().Match(error.Message);
            if (!match.Success || error.Project is not { } path || !projects.ContainsKey(path)
                || !Packages.TryGetValue(match.Groups["assembly"].Value.Trim(), out var version))
            {
                continue;
            }

            var id = Packages.Keys.First(k => k.Equals(match.Groups["assembly"].Value.Trim(), StringComparison.OrdinalIgnoreCase));
            var text = changed.TryGetValue(path, out var done) ? done : projects[path];
            var updated = PackageReferences.Add(text, id, version);
            if (updated != text)
            {
                changed[path] = updated;
                fixes.Add(new BuildFix(Name, path, WindowsOnly.Contains(id)
                    ? $"added {id} {version} (Windows only: it throws PlatformNotSupportedException on Linux and macOS)"
                    : $"added {id} {version}"));
            }
        }

        return new BuildFixerOutput(changed, fixes);
    }
}

/// <summary>
/// NU1605, "Detected package downgrade: X from 2.0 to 1.0": a project pins X at 1.0 while something it uses needs at least
/// 2.0. Raises every <c>PackageReference</c> that pins X at exactly 1.0 to 2.0, which is what NuGet's message asks for. A
/// pin written another way (a range, a <c>Version</c> element, central package management) is left for a person, and so
/// is a downgrade reported with more than one higher version.
/// </summary>
public sealed partial class PackageDowngradeFixer : IBuildFixer
{
    public string Name => "package-downgrade";

    [GeneratedRegex(@"Detected package downgrade: (?<id>\S+) from (?<high>\S+) to (?<low>\S+?)\.(?:\s|$)")]
    private static partial Regex Downgrade();

    public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors)
    {
        var targets = errors
            .Where(e => e.Code == "NU1605")
            .Select(e => Downgrade().Match(e.Message))
            .Where(m => m.Success)
            .GroupBy(m => (Id: m.Groups["id"].Value.ToLowerInvariant(), Low: m.Groups["low"].Value))
            .Select(g => (g.Key.Id, g.Key.Low, Highs: g.Select(m => m.Groups["high"].Value).Distinct(StringComparer.Ordinal).ToList()))
            .Where(t => t.Highs.Count == 1)
            .ToList();
        if (targets.Count == 0)
        {
            return BuildFixerOutput.None;
        }

        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixes = new List<BuildFix>();
        foreach (var (path, text) in projects)
        {
            var updated = text;
            foreach (var (id, low, highs) in targets)
            {
                var next = PackageReferences.SetVersion(updated, id, low, highs[0]);
                if (next != updated)
                {
                    fixes.Add(new BuildFix(Name, path, $"{PackageReferences.IncludeOf(updated, id)} {low} -> {highs[0]}"));
                    updated = next;
                }
            }

            if (updated != text)
            {
                changed[path] = updated;
            }
        }

        return new BuildFixerOutput(changed, fixes);
    }
}

/// <summary>
/// NU1603, "P depends on X (&gt;= 1.0) but X 1.0 was not found. X 1.2 was resolved instead." (ADR 0167): the pinned version
/// is not on the feed, and restore used a higher one. Raises every <c>PackageReference</c> that pins X at exactly 1.0 to
/// 1.2, the version the build already uses, as <see cref="PackageDowngradeFixer"/> does for NU1605. A pin written another
/// way, or a message naming more than one resolved version, is left for a person.
/// </summary>
public sealed partial class MissingVersionFixer : IBuildFixer
{
    public string Name => "missing-version";

    [GeneratedRegex(@"depends on (?<id>\S+) \(>= (?<low>[^)\s]+)\) but \k<id> \k<low> was not found\. \k<id> (?<high>\S+?) was resolved instead")]
    private static partial Regex Missing();

    public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors)
    {
        var targets = errors
            .Where(e => e.Code == "NU1603")
            .Select(e => Missing().Match(e.Message))
            .Where(m => m.Success)
            .GroupBy(m => (Id: m.Groups["id"].Value.ToLowerInvariant(), Low: m.Groups["low"].Value))
            .Select(g => (g.Key.Id, g.Key.Low, Highs: g.Select(m => m.Groups["high"].Value).Distinct(StringComparer.Ordinal).ToList()))
            .Where(t => t.Highs.Count == 1)
            .ToList();
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixes = new List<BuildFix>();
        foreach (var (path, text) in projects)
        {
            var updated = text;
            foreach (var (id, low, highs) in targets)
            {
                var next = PackageReferences.SetVersion(updated, id, low, highs[0]);
                if (next != updated)
                {
                    fixes.Add(new BuildFix(Name, path, $"{PackageReferences.IncludeOf(updated, id)} {low} -> {highs[0]}"));
                    updated = next;
                }
            }

            if (updated != text)
            {
                changed[path] = updated;
            }
        }

        return targets.Count == 0 ? BuildFixerOutput.None : new BuildFixerOutput(changed, fixes);
    }
}

/// <summary>
/// NU1510, "PackageReference X will not be pruned. This package is automatically available...": the target framework
/// already provides X, so the reference is removed from the project the error names, as NuGet's message asks.
/// </summary>
public sealed partial class FrameworkProvidedPackageFixer : IBuildFixer
{
    public string Name => "framework-provided-package";

    [GeneratedRegex(@"PackageReference (?<id>\S+) will not be pruned\.")]
    private static partial Regex Unneeded();

    public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors)
    {
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixes = new List<BuildFix>();
        foreach (var error in errors.Where(e => e.Code == "NU1510"))
        {
            var match = Unneeded().Match(error.Message);
            var path = new[] { error.File, error.Project }.FirstOrDefault(p => p is not null && projects.ContainsKey(p));
            if (!match.Success || path is null)
            {
                continue;
            }

            var text = changed.TryGetValue(path, out var done) ? done : projects[path];
            var id = match.Groups["id"].Value;
            var updated = PackageReferences.Remove(text, id);
            if (updated != text)
            {
                changed[path] = updated;
                fixes.Add(new BuildFix(Name, path, $"removed {id}"));
            }
        }

        return new BuildFixerOutput(changed, fixes);
    }
}

/// <summary><c>PackageReference</c> edits on project text that keep everything else as written.</summary>
internal static partial class PackageReferences
{
    [GeneratedRegex(@"<PackageReference\b[^>]*?/?>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"^[ \t]*<PackageReference\b(?<attrs>(?:[^>/""]|""[^""]*"")*)(?:/>|>.*?</PackageReference>)[ \t]*(?:\r?\n|$)",
        RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Element();

    [GeneratedRegex(@"\bInclude\s*=\s*""(?<value>[^""]*)""")]
    private static partial Regex IncludeAttribute();

    [GeneratedRegex(@"\bVersion\s*=\s*""(?<value>[^""]*)""")]
    private static partial Regex VersionAttribute();

    private static bool Includes(string tag, string id) =>
        IncludeAttribute().Match(tag) is { Success: true } include
        && include.Groups["value"].Value.Trim().Equals(id, StringComparison.OrdinalIgnoreCase);

    /// <summary>The package ID as the project spells it, or <paramref name="id"/> when it has no such reference.</summary>
    public static string IncludeOf(string text, string id) =>
        Tag().Matches(text).Where(t => Includes(t.Value, id)).Select(t => IncludeAttribute().Match(t.Value).Groups["value"].Value.Trim())
            .FirstOrDefault() ?? id;

    /// <summary>Every <c>PackageReference Include="id"</c> with <c>Version="from"</c> exactly gets <c>Version="to"</c>.</summary>
    public static string SetVersion(string text, string id, string from, string to) =>
        Tag().Replace(text, tag =>
        {
            if (!Includes(tag.Value, id) || VersionAttribute().Match(tag.Value) is not { Success: true } version
                || version.Groups["value"].Value != from)
            {
                return tag.Value;
            }

            var value = version.Groups["value"];
            return tag.Value[..value.Index] + to + tag.Value[(value.Index + value.Length)..];
        });

    /// <summary>
    /// The text with <c>PackageReference Include="id" Version="version"</c> after the last <c>PackageReference</c> line, or
    /// in a new <c>ItemGroup</c> before <c>&lt;/Project&gt;</c>. Unchanged when it already references <paramref name="id"/>
    /// at any version, or when it has neither.
    /// </summary>
    public static string Add(string text, string id, string version)
    {
        if (Tag().Matches(text).Any(t => Includes(t.Value, id)))
        {
            return text;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var reference = $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";
        if (Element().Matches(text).LastOrDefault() is { } last)
        {
            var indent = last.Value[..(last.Value.Length - last.Value.TrimStart(' ', '\t').Length)];
            var end = last.Index + last.Value.TrimEnd('\r', '\n').Length;
            return text[..end] + newline + indent + reference + text[end..];
        }

        var close = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        return close < 0
            ? text
            : text[..close] + $"  <ItemGroup>{newline}    {reference}{newline}  </ItemGroup>{newline}" + text[close..];
    }

    /// <summary>The text without its <c>PackageReference Include="id"</c> elements, each with its own line.</summary>
    public static string Remove(string text, string id) =>
        Element().Replace(text, element => Includes(element.Groups["attrs"].Value, id) ? string.Empty : element.Value);
}

/// <summary>
/// A deterministic fix to a solution file (ADR 0200). Same rules as <see cref="IBuildFixer"/>: pure, idempotent, and it
/// leaves what it doesn't need to touch.
/// </summary>
public interface ISolutionFixer
{
    string Name { get; }

    /// <param name="solutions">The <c>.sln</c> and <c>.slnx</c> files at the top of the app folder, by file name.</param>
    /// <param name="errors">The last build's distinct errors.</param>
    /// <param name="projectExists">Whether a project file is there, by path relative to the app folder (it may start with <c>../</c>).</param>
    BuildFixerOutput Fix(IReadOnlyDictionary<string, string> solutions, IReadOnlyList<BuildError> errors, Func<string, bool> projectExists);
}

/// <summary>
/// MSB3202, "The project file "P" was not found": a solution lists a project that isn't there, such as a private
/// submodule or a deleted project, and restore fails for the whole solution (ADR 0200, #227). Takes that project out of
/// the solution, so the rest compiles. <c>ProjectReference</c>s to it are left alone: they then fail to compile, visibly,
/// for a person. A listed project whose file is there is never removed.
/// </summary>
public sealed partial class MissingProjectFixer : ISolutionFixer
{
    public string Name => "missing-project";

    [GeneratedRegex(@"The project file ""(?<path>[^""]+)"" was not found")]
    private static partial Regex NotFound();

    [GeneratedRegex(@"^Project\(""\{[^}]+\}""\)\s*=\s*""(?<name>[^""]*)""\s*,\s*""(?<path>[^""]+)""\s*,\s*""(?<guid>\{[^}]+\})""[^\n]*\n(?:(?!EndProject\b)[^\n]*\n)*?EndProject[^\n]*\n?", RegexOptions.Multiline)]
    private static partial Regex SlnProject();

    [GeneratedRegex(@"[ \t]*<Project\s+Path=""(?<path>[^""]+)""[^>]*?(?:/>|>.*?</Project>)[ \t]*\r?\n?", RegexOptions.Singleline)]
    private static partial Regex SlnxProject();

    public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> solutions, IReadOnlyList<BuildError> errors, Func<string, bool> projectExists)
    {
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixes = new List<BuildFix>();
        foreach (var error in errors.Where(e => e.Code == "MSB3202"))
        {
            if (error.Project is not { } solution || !solutions.ContainsKey(solution) || NotFound().Match(error.Message) is not { Success: true } match)
            {
                continue;
            }

            var missing = FileName(match.Groups["path"].Value);
            var text = changed.TryGetValue(solution, out var done) ? done : solutions[solution];
            var folder = Path.GetDirectoryName(solution)?.Replace('\\', '/') ?? "";
            bool Gone(string path) =>
                string.Equals(FileName(path), missing, StringComparison.OrdinalIgnoreCase)
                && !projectExists(Normalize(folder.Length == 0 ? path : folder + "/" + path));

            var slnx = solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);
            foreach (Match entry in (slnx ? SlnxProject() : SlnProject()).Matches(text).Reverse())
            {
                var path = entry.Groups["path"].Value;
                if (!Gone(path))
                {
                    continue;
                }

                text = text.Remove(entry.Index, entry.Length);
                if (!slnx)
                {
                    // Its build configurations, its place in a solution folder and other projects' build order on it.
                    var guid = entry.Groups["guid"].Value;
                    text = string.Concat(text.Split('\n').Select(l => l + "\n").Where(l => !l.Contains(guid, StringComparison.OrdinalIgnoreCase)))[..^1];
                }

                changed[solution] = text;
                fixes.Add(new BuildFix(Name, solution,
                    $"removed {path.Replace('\\', '/')} from the solution: the project file is not there (MSB3202). Projects that reference it now fail to compile, for a person to resolve."));
            }
        }

        return new BuildFixerOutput(changed, fixes);
    }

    private static string FileName(string path) => Path.GetFileName(path.Replace('\\', '/'));

    /// <summary>Folds <c>dir/../</c> segments, keeping leading <c>../</c>.</summary>
    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part is "." or "")
            {
                continue;
            }

            if (part == ".." && parts.Count > 0 && parts[^1] != "..")
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }
}
