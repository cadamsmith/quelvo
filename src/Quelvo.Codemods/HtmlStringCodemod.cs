using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework, moves System.Web's HTML string types to
/// <c>Microsoft.AspNetCore.Html</c> (ADR 0098): <c>IHtmlString</c> becomes <c>IHtmlContent</c>, and <c>HtmlString</c>
/// keeps its name and its <c>string</c> constructor there.
/// </summary>
/// <remarks>
/// <para>Razor writes an <c>IHtmlContent</c> without encoding it, as MVC 5 did an <c>IHtmlString</c>, so a helper a view
/// calls (<c>@PlatformLayout.Header()</c>) renders the same. Same projects as <c>httpcontext-current-accessor</c>
/// (ADR 0096): <c>Microsoft.NET.Sdk</c> with <c>Microsoft.AspNetCore.App</c>, where <c>Microsoft.AspNetCore.Html</c> is
/// available and <c>System.Web</c> has neither type. The file gets <c>using Microsoft.AspNetCore.Html;</c>.</para>
/// <para>Left to fail to compile: <c>ToHtmlString()</c> (<c>IHtmlContent</c> has none; <c>HtmlString.Value</c> or a
/// <c>TextWriter</c> is the choice), and a type of the project's own named <c>IHtmlString</c> or <c>HtmlString</c>, for
/// which the file is left alone.</para>
/// </remarks>
public sealed partial class HtmlStringCodemod : IProjectCodemod
{
    private const string HtmlNamespace = "Microsoft.AspNetCore.Html";

    public string Name => "ihtmlstring-to-ihtmlcontent";

    public bool CanApply(ProjectSnapshot project) =>
        LibrarySdk().IsMatch(project.ProjectText)
        && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("HtmlString", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key) && f.Value.Contains("HtmlString", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        if (sources.Any(s => s.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
                .Any(t => t.Identifier.ValueText is "IHtmlString" or "HtmlString")))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root) in sources)
        {
            var names = root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(n => n.Identifier.ValueText is "IHtmlString" or "HtmlString" && !IsMemberName(n) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
                .ToList();
            if (names.Count == 0)
            {
                continue;
            }

            var edits = names.Where(n => n.Identifier.ValueText == "IHtmlString").Select(n => (n.Span, "IHtmlContent")).ToList();

            // System.Web.IHtmlString, written out.
            foreach (var qualified in root.DescendantNodes().OfType<QualifiedNameSyntax>()
                         .Where(q => q.Left.ToString() == "System.Web" && q.Right.Identifier.ValueText is "IHtmlString" or "HtmlString"))
            {
                edits.RemoveAll(e => qualified.Span.Contains(e.Span));
                edits.Add((qualified.Span, qualified.Right.Identifier.ValueText == "IHtmlString" ? "IHtmlContent" : "HtmlString"));
            }

            if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), HtmlNamespace) is { } usings)
            {
                edits.Add(usings);
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    /// <summary>The name after a dot (<c>x.HtmlString</c>), which is a member, not the type.</summary>
    private static bool IsMemberName(IdentifierNameSyntax name) =>
        name.Parent is MemberAccessExpressionSyntax access && access.Name == name
        || name.Parent is QualifiedNameSyntax qualified && qualified.Right == name && qualified.Left.ToString() != "System.Web";

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();
}
