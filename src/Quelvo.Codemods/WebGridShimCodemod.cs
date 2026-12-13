using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// System.Web.Helpers' <c>WebGrid</c>, ported from ASP.NET Web Stack (Apache-2.0) into the project as
/// <c>SystemWebHelpers.cs</c> in <c>{RootNamespace}.SystemWebHelpers</c> (ADR 0230).
/// </summary>
/// <remarks>
/// <para>Applies to an SDK-style project whose views or C# name <c>WebGrid</c>, <c>WebGridColumn</c>, <c>WebGridRow</c>
/// or <c>WebGridPagerModes</c>. MVC 5 views saw them without a <c>@using</c>, because the Razor host imported
/// <c>System.Web.Helpers</c>, so the shim's namespace is added to the <c>_ViewImports.cshtml</c> over each view that uses
/// them, and a view's own <c>@using System.Web.Helpers</c> becomes the shim's.</para>
/// <para>The grid read the request from <c>HttpContext.Current</c>; the shim takes it as its first constructor argument.
/// In a view, <c>new WebGrid(...)</c> becomes <c>new WebGrid(Context, ...)</c>. In C#, it is left with a note.</para>
/// <para>Left: a project that declares a type named like one of the shim's (<c>SortDirection</c> included), or has a
/// <c>SystemWebHelpers.cs</c> of its own.</para>
/// </remarks>
public sealed partial class WebGridShimCodemod : IProjectCodemod
{
    private const string Folder = "SystemWebHelpers";
    private const string Marker = "web-grid-shim (ADR 0230)";
    private const string TemplateNamespace = "Quelvo.Shims.SystemWebHelpers";
    private const string ViewImports = "_ViewImports.cshtml";

    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "WebGrid", "WebGridColumn", "WebGridRow", "WebGridPagerModes", "SortDirection",
    };

    private static readonly Lazy<string> Template = new(() =>
    {
        using var stream = typeof(WebGridShimCodemod).Assembly.GetManifestResourceStream("Quelvo.Codemods.Shims.SystemWebHelpers.txt")
                           ?? throw new InvalidOperationException("The WebGrid shim resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    });

    public string Name => "web-grid-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsCandidate(f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        var shimPath = folder + Folder + ".cs";
        var exists = project.Files.TryGetValue(shimPath, out var existing);
        if ((exists && !existing!.Contains(Marker, StringComparison.Ordinal))
            || project.Files.Any(f => IsCSharp(f.Key) && f.Key != shimPath && Types.Any(t => f.Value.Contains(t, StringComparison.Ordinal))
                                      && CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
                                          .Any(d => Types.Contains(d.Identifier.ValueText))))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: WebGrid is left: the project already declares a type named like one of the shim's, or a file named {Folder}.cs (ADR 0230)."]);
        }

        var shimNamespace = $"{ConfigurationStaticAccessorCodemod.RootNamespace(project)}.{Folder}";
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        var views = new List<string>();
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => IsCandidate(f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            newline ??= ConstructorInjection.NewlineOf(content);
            if (IsCSharp(path))
            {
                if (NewGrid().IsMatch(content))
                {
                    notes.Add($"{path}: new WebGrid(...) is left: the shim takes the request's HttpContext as its first argument; pass it, "
                              + $"and use {shimNamespace} (ADR 0230).");
                }

                continue;
            }

            views.Add(path);
            var rewritten = NewGrid().Replace(content, m => m.Groups["empty"].Success ? "new WebGrid(Context)" : "new WebGrid(Context, ");
            rewritten = HelpersUsing().Replace(rewritten, $"@using {shimNamespace}");
            if (rewritten != content)
            {
                files[path] = rewritten;
            }
        }

        foreach (var imports in views.Select(v => ImportsFor(project, folder, v)).Distinct(StringComparer.Ordinal))
        {
            var text = files.TryGetValue(imports, out var changed) && changed is not null ? changed
                : project.Files.TryGetValue(imports, out var current) ? current : null;
            if (WithUsing(text, shimNamespace, newline ?? "\n") is { } updated)
            {
                files[imports] = updated;
            }
        }

        if (!exists)
        {
            files[shimPath] = Template.Value.Replace(TemplateNamespace, shimNamespace, StringComparison.Ordinal).ReplaceLineEndings(newline ?? "\n");
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsCandidate(string path, string content) =>
        (IsCSharp(path) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
        && !content.Contains(Marker, StringComparison.Ordinal)
        && TypeName().IsMatch(content);

    /// <summary>
    /// The <c>_ViewImports.cshtml</c> nearest the view, in its folder or one above it inside the project; else a new one
    /// in the view's top folder (<c>Views</c>, <c>Areas/X/Views</c>), or its own folder.
    /// </summary>
    internal static string ImportsFor(ProjectSnapshot project, string projectFolder, string view)
    {
        var dir = view.Contains('/', StringComparison.Ordinal) ? view[..view.LastIndexOf('/')] : "";
        for (var at = dir; ; at = at.Contains('/', StringComparison.Ordinal) ? at[..at.LastIndexOf('/')] : "")
        {
            var candidate = (at.Length == 0 ? "" : at + "/") + ViewImports;
            if (project.Files.ContainsKey(candidate))
            {
                return candidate;
            }

            if (at.Length == 0 || at.Length + 1 <= projectFolder.Length)
            {
                break;
            }
        }

        var segments = dir.Split('/');
        var views = Array.FindLastIndex(segments, s => s.Equals("Views", StringComparison.OrdinalIgnoreCase) || s.Equals("Pages", StringComparison.OrdinalIgnoreCase));
        return (views >= 0 ? string.Join('/', segments[..(views + 1)]) : dir) is { Length: > 0 } top ? top + "/" + ViewImports : ViewImports;
    }

    /// <summary>The imports with <c>@using {ns}</c> after their last <c>@using</c>, or null when they have it.</summary>
    internal static string? WithUsing(string? text, string ns, string newline)
    {
        var line = $"@using {ns}";
        if (text is null)
        {
            return line + newline;
        }

        if (Regex.IsMatch(text, $@"^\s*{Regex.Escape(line)}\s*$", RegexOptions.Multiline))
        {
            return null;
        }

        var last = Regex.Matches(text, @"^[ \t]*@using[^\r\n]*(\r?\n|$)", RegexOptions.Multiline).LastOrDefault();
        if (last is null)
        {
            return line + newline + text;
        }

        var end = last.Index + last.Length;
        return last.Value.EndsWith('\n') ? text[..end] + line + newline + text[end..] : text[..end] + newline + line + text[end..];
    }

    [GeneratedRegex(@"(?<![\w.])(WebGrid|WebGridColumn|WebGridRow|WebGridPagerModes)\b")]
    private static partial Regex TypeName();

    [GeneratedRegex(@"\bnew\s+WebGrid\s*\((?!\s*Context\b)(?<empty>\s*\))?")]
    private static partial Regex NewGrid();

    [GeneratedRegex(@"^[ \t]*@using\s+System\.Web\.Helpers[ \t]*;?[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex HelpersUsing();
}
