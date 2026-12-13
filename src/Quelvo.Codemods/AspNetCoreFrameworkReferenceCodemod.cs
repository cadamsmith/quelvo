using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a class library built on the System.Web pipeline <c>&lt;FrameworkReference Include="Microsoft.AspNetCore.App" /&gt;</c>
/// (ADR 0095): on .NET 10 its request, response, context and HTML types come from ASP.NET Core's shared framework,
/// which only the Web SDK references by itself.
/// </summary>
/// <remarks>
/// <para>Applies to an SDK-style project on <c>Microsoft.NET.Sdk</c> (not the Web SDK) with one <c>net5.0</c>-or-later
/// <c>TargetFramework</c>, after <c>tfm-bump</c>, that still references the <c>System.Web</c> assembly and whose own C#
/// code names a pipeline type (<c>HttpContext</c>, <c>HttpRequest</c>, <c>HttpResponse</c>, their <c>Base</c> forms,
/// <c>HttpCookie</c>, <c>IHttpModule</c>, <c>IHttpHandler</c>, <c>HttpApplication</c>, <c>IHtmlString</c>,
/// <c>HtmlString</c>, and the routing types <c>route-value-dictionary</c> moves, ADR 0202). A library that only uses <c>HttpUtility</c> is left: .NET 10 has that in its own <c>System.Web</c>
/// facade.</para>
/// <para>The reference goes in its own <c>ItemGroup</c> before the first <c>ItemGroup</c> (or before
/// <c>&lt;/Project&gt;</c>). It changes no code: the types keep failing to compile until their uses are rewritten, but
/// the rewrites (<c>IHtmlContent</c>, <c>Microsoft.AspNetCore.Http</c>) need it there.</para>
/// </remarks>
public sealed partial class AspNetCoreFrameworkReferenceCodemod : IProjectCodemod
{
    private const string Framework = "Microsoft.AspNetCore.App";

    private static readonly HashSet<string> PipelineTypes = new(StringComparer.Ordinal)
    {
        "HttpContext", "HttpContextBase", "HttpContextWrapper", "HttpRequest", "HttpRequestBase", "HttpResponse", "HttpResponseBase",
        "HttpCookie", "IHttpModule", "IHttpHandler", "HttpApplication", "IHtmlString", "HtmlString",
        // ADR 0202: the routing types route-value-dictionary moves to Microsoft.AspNetCore.Routing.
        "RouteValueDictionary", "RouteData", "RouteBase", "RouteCollection", "VirtualPathData", "IRouteConstraint", "IRouteHandler",
    };

    public string Name => "aspnetcore-framework-reference";

    public bool CanApply(ProjectSnapshot project) =>
        LibrarySdk().IsMatch(project.ProjectText)
        && ModernTargetFramework().IsMatch(project.ProjectText)
        && SystemWebReference().IsMatch(project.ProjectText)
        && !project.ProjectText.Contains(Framework, StringComparison.OrdinalIgnoreCase);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project) || !NamesPipelineType(project))
        {
            return ProjectChanges.None;
        }

        return WithFrameworkReference(project.ProjectText) is { } text
            ? new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, [])
            : ProjectChanges.None;
    }

    /// <summary>
    /// The project text with the <c>Microsoft.AspNetCore.App</c> reference in its own <c>ItemGroup</c>, or null when the
    /// project isn't on <c>Microsoft.NET.Sdk</c>, already has it, or has nowhere to put it. For other codemods whose
    /// rewrites need the shared framework in a library (ADR 0208).
    /// </summary>
    public static string? WithFrameworkReference(string text)
    {
        if (!LibrarySdk().IsMatch(text) || text.Contains(Framework, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var group = $"  <ItemGroup>{newline}    <FrameworkReference Include=\"{Framework}\" />{newline}  </ItemGroup>{newline}{newline}";
        var at = FirstItemGroup().Match(text) is { Success: true } first ? first.Index : text.LastIndexOf("</Project>", StringComparison.Ordinal);
        return at < 0 ? null : text[..at] + group + text[at..];
    }

    private static bool NamesPipelineType(ProjectSnapshot project) =>
        project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                                 && PipelineTypes.Any(t => f.Value.Contains(t, StringComparison.Ordinal)))
            .Any(f => CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
                .Any(n => PipelineTypes.Contains(n.Identifier.ValueText) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null));

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();

    [GeneratedRegex(@"<TargetFramework>\s*net([5-9]|\d\d)\.\d+\s*</TargetFramework>", RegexOptions.IgnoreCase)]
    private static partial Regex ModernTargetFramework();

    [GeneratedRegex(@"<Reference\s+Include\s*=\s*""System\.Web(?:\s*,[^""]*)?""", RegexOptions.IgnoreCase)]
    private static partial Regex SystemWebReference();

    [GeneratedRegex(@"^[ \t]*<ItemGroup\b", RegexOptions.Multiline)]
    private static partial Regex FirstItemGroup();
}
