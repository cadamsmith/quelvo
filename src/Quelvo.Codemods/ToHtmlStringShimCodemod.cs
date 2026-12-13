using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project that calls <c>ToHtmlString()</c> an extension method of that name on ASP.NET Core's
/// <c>IHtmlContent</c>: the HTML the content writes, as a string, which is what MVC 5's <c>IHtmlString.ToHtmlString()</c>
/// returned for an <c>MvcHtmlString</c>, a helper's result or <c>Html.Raw(...)</c>.
/// </summary>
/// <remarks>
/// <para>MVC 5's helpers return <c>MvcHtmlString</c>; ASP.NET Core's return <c>IHtmlContent</c>, which has no string of
/// its own, only <c>WriteTo(writer, encoder)</c>. <c>HtmlString</c>'s <c>Value</c> is returned as it is; other content
/// is written with <c>HtmlEncoder.Default</c>, the encoder a view writes it with. A class that keeps its own
/// <c>ToHtmlString()</c> (<c>ihtmlstring-writeto</c>) is called as before: an instance method wins over an extension.</para>
/// <para>In a web project, or a class library on ASP.NET Core's shared framework, that is not a test project. The
/// project gets <c>HtmlStrings/ToHtmlStringExtensions.cs</c> in <c>{RootNamespace}.HtmlStrings</c>; each C# file that
/// calls <c>ToHtmlString()</c> gets <c>using</c> it, and the <c>_ViewImports.cshtml</c> over each view that does gets
/// <c>@using</c> it. Left with a note: a project that declares its own <c>ToHtmlString</c> extension method.</para>
/// </remarks>
public sealed partial class ToHtmlStringShimCodemod : IProjectCodemod
{
    private const string Folder = "HtmlStrings";
    private const string Marker = "Was MVC 5's IHtmlString.ToHtmlString()";

    public string Name => "tohtmlstring-shim";

    public bool CanApply(ProjectSnapshot project) =>
        HttpExceptionShimCodemod.OnAspNetCore(project)
        && project.Files.Any(f => IsCandidate(f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        var shimPath = $"{folder}{Folder}/ToHtmlStringExtensions.cs";
        var shimNamespace = $"{ConfigurationStaticAccessorCodemod.RootNamespace(project)}.{Folder}";
        var exists = project.Files.TryGetValue(shimPath, out var existing);
        if ((exists && !existing!.Contains(Marker, StringComparison.Ordinal))
            || project.Files.Any(f => IsCSharp(f.Key) && f.Key != shimPath && f.Value.Contains("ToHtmlString(this", StringComparison.Ordinal)
                                      && CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                                          .Any(m => m.Identifier.ValueText == "ToHtmlString" && m.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: ToHtmlString() is left: the project declares its own ToHtmlString extension method, or a file {shimPath}."]);
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var views = new List<string>();
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => f.Key != shimPath && IsCandidate(f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            newline ??= ConstructorInjection.NewlineOf(content);
            if (!IsCSharp(path))
            {
                views.Add(path);
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(IsCall)
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), shimNamespace) is { } usings)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, [usings]);
            }
        }

        foreach (var imports in views.Select(v => WebGridShimCodemod.ImportsFor(project, folder, v)).Distinct(StringComparer.Ordinal))
        {
            var text = files.TryGetValue(imports, out var changed) && changed is not null ? changed
                : project.Files.TryGetValue(imports, out var current) ? current : null;
            if (WebGridShimCodemod.WithUsing(text, shimNamespace, newline ?? "\n") is { } updated)
            {
                files[imports] = updated;
            }
        }

        if (!exists && (files.Count > 0 || views.Count > 0))
        {
            files[shimPath] = ShimText(shimNamespace, newline ?? "\n");
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    private static bool IsCall(InvocationExpressionSyntax call) =>
        call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToHtmlString" }, ArgumentList.Arguments.Count: 0 };

    private static bool IsCandidate(string path, string content) =>
        (IsCSharp(path) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
        && !content.Contains(Marker, StringComparison.Ordinal)
        && Call().IsMatch(content);

    private static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static string ShimText(string ns, string newline) => string.Join(newline,
    [
        "#nullable disable",
        "",
        "using System.IO;",
        "using System.Text.Encodings.Web;",
        "using Microsoft.AspNetCore.Html;",
        "",
        $"namespace {ns}",
        "{",
        "    /// <summary>",
        $"    /// {Marker}: the HTML that content writes, as a string. MVC 5's helpers returned an MvcHtmlString; ASP.NET",
        "    /// Core's return IHtmlContent, which writes itself to a TextWriter.",
        "    /// </summary>",
        "    internal static class ToHtmlStringExtensions",
        "    {",
        "        public static string ToHtmlString(this IHtmlContent content)",
        "        {",
        "            if (content is HtmlString html)",
        "            {",
        "                return html.Value;",
        "            }",
        "",
        "            using var writer = new StringWriter();",
        "            content.WriteTo(writer, HtmlEncoder.Default);",
        "            return writer.ToString();",
        "        }",
        "    }",
        "}",
        "",
    ]);

    [GeneratedRegex(@"\.ToHtmlString\(\s*\)")]
    private static partial Regex Call();
}
