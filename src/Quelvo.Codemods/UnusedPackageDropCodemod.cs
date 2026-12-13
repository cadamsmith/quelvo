using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// A package with no build for modern .NET, and the namespaces its code would name. Each one is here because a real run
/// stopped on it.
/// </summary>
public sealed record FrameworkOnlyPackage(string Id, IReadOnlyList<string> Namespaces, string Source);

/// <summary>
/// Drops a <c>&lt;PackageReference&gt;</c> to a package that has no build for modern .NET when nothing in the project
/// uses it (ADR 0155). Restore refuses such a package (NU1202) and stops the whole build, even when the only code that
/// used it was commented out long ago.
/// </summary>
/// <remarks>
/// <para>Runs after <c>sdk-style-conversion</c> and <c>package-map</c>, and before <c>views-webconfig-to-viewimports</c>,
/// so a view folder's <c>Web.config</c> namespaces still count as a use.</para>
/// <para>A use is the namespace's first segment as an identifier in C# code (Roslyn, so comments and inactive
/// <c>#if</c> blocks don't count), a <c>&lt;Using&gt;</c> item in the project, or the namespace as a word outside a
/// comment in a view, page or config file. A package that is used is left alone: restore still fails on it, which is
/// the honest result, since its code needs a replacement.</para>
/// </remarks>
public sealed partial class UnusedPackageDropCodemod(IReadOnlyList<FrameworkOnlyPackage>? packages = null) : IProjectCodemod
{
    public static IReadOnlyList<FrameworkOnlyPackage> DefaultPackages { get; } =
    [
        // The old reCAPTCHA helper for MVC: net20 and net40 builds only. UC Davis CRP references it and uses it nowhere
        // (ADR 0154).
        new("recaptcha", ["Recaptcha"], "ADR 0154"),
        // MVC 5's futures (namespace Microsoft.Web.Mvc). Bonobo Git Server's test project references it without using it.
        new("Microsoft.AspNet.Mvc.Futures", ["Microsoft.Web.Mvc"], "ADR 0186"),
    ];

    private static readonly string[] MarkupExtensions =
        [".cshtml", ".vbhtml", ".aspx", ".ascx", ".master", ".asax", ".ashx", ".asmx", ".config"];

    private readonly IReadOnlyList<FrameworkOnlyPackage> _packages = packages ?? DefaultPackages;

    public string Name => "unused-package-drop";

    public bool CanApply(ProjectSnapshot project) => Referenced(project.ProjectText).Any();

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        var text = project.ProjectText;
        var notes = new List<string>();
        foreach (var (package, element) in Referenced(text).Reverse().ToList())
        {
            if (IsUsed(project, package))
            {
                continue;
            }

            var version = element.Groups["version"].Success ? $" {element.Groups["version"].Value}" : "";
            text = RemoveLine(text, element.Index, element.Length);
            notes.Insert(0, $"{project.ProjectFile}: dropped the package {package.Id}{version}. It has no build for modern .NET, "
                + $"so restore would refuse it, and no code in the project names {string.Join(" or ", package.Namespaces)}.");
        }

        return notes.Count == 0
            ? ProjectChanges.None
            : new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, notes);
    }

    /// <summary>The package references in the project text that this codemod knows, in document order.</summary>
    private IEnumerable<(FrameworkOnlyPackage Package, Match Element)> Referenced(string projectText) =>
        from Match element in PackageReferenceElement().Matches(projectText)
        let package = _packages.FirstOrDefault(p => string.Equals(p.Id, element.Groups["id"].Value, StringComparison.OrdinalIgnoreCase))
        where package is not null
        select (package, element);

    private static bool IsUsed(ProjectSnapshot project, FrameworkOnlyPackage package)
    {
        var roots = package.Namespaces.Select(n => n.Split('.')[0]).ToHashSet(StringComparer.Ordinal);
        if (UsingItem().Matches(project.ProjectText).Any(m => package.Namespaces.Any(n => IsNamespaceOrChild(m.Groups["ns"].Value, n))))
        {
            return true;
        }

        foreach (var (path, content) in project.Files)
        {
            if (path == project.ProjectFile || !package.Namespaces.Any(n => content.Contains(n, StringComparison.Ordinal)))
            {
                continue;
            }

            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                var root = CSharpSyntaxTree.ParseText(content).GetRoot();
                if (root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => roots.Contains(n.Identifier.ValueText)))
                {
                    return true;
                }
            }
            else if (MarkupExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                var code = MarkupComment().Replace(content, "");
                if (package.Namespaces.Any(n => Regex.IsMatch(code, $@"(?<![\w.]){Regex.Escape(n)}\b")))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNamespaceOrChild(string candidate, string ns) =>
        candidate == ns || candidate.StartsWith(ns + ".", StringComparison.Ordinal);

    /// <summary>Removes the element with its whole line when nothing else is on that line.</summary>
    private static string RemoveLine(string text, int start, int length)
    {
        var lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
        {
            lineStart--;
        }

        var lineEnd = start + length;
        while (lineEnd < text.Length && text[lineEnd] is ' ' or '\t')
        {
            lineEnd++;
        }

        var ownLine = (lineStart == 0 || text[lineStart - 1] == '\n') && (lineEnd == text.Length || text[lineEnd] is '\r' or '\n');
        if (!ownLine)
        {
            return text[..start] + text[(start + length)..];
        }

        if (lineEnd < text.Length && text[lineEnd] == '\r')
        {
            lineEnd++;
        }

        if (lineEnd < text.Length && text[lineEnd] == '\n')
        {
            lineEnd++;
        }

        return text[..lineStart] + text[lineEnd..];
    }

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(?<id>[^""]+)""(?:[^>]*?\bVersion\s*=\s*""(?<version>[^""]*)"")?[^>]*?(?:/>|>.*?</PackageReference\s*>)", RegexOptions.Singleline)]
    private static partial Regex PackageReferenceElement();

    [GeneratedRegex(@"<Using\s+Include\s*=\s*""(?<ns>[^""]+)""")]
    private static partial Regex UsingItem();

    // Razor @* *@, Web Forms <%-- --%> and XML/HTML <!-- --> comments.
    [GeneratedRegex(@"@\*.*?\*@|<%--.*?--%>|<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex MarkupComment();
}
