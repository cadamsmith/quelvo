using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// <c>HttpContext.Current</c> in an <c>#if DEBUG</c> branch, and <c>IsDebuggingEnabled</c> (ADR 0126).
/// </summary>
public sealed partial class HttpContextCurrentAccessorCodemod
{
    private static readonly CSharpParseOptions Debug = CSharpParseOptions.Default.WithPreprocessorSymbols("DEBUG");

    /// <summary>
    /// The file parsed as a Debug build sees it, when the default parse leaves some of it as inactive text: the nodes there
    /// that the default parse has none for. A Debug build compiles them, so they need the same rewrite.
    /// </summary>
    private static (SyntaxNode Root, IReadOnlyList<TextSpan> Inactive)? DebugOnly(string content, SyntaxNode root)
    {
        if (!content.Contains("#if", StringComparison.Ordinal))
        {
            return null;
        }

        var inactive = root.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia)).Select(t => t.Span).ToList();
        return inactive.Count == 0 ? null : (CSharpSyntaxTree.ParseText(content, Debug).GetRoot(), inactive);
    }

    /// <summary>
    /// What <c>HttpContext.Current.IsDebuggingEnabled</c> becomes: <c>&lt;compilation debug&gt;</c> in Web.config, for each
    /// environment a transform changes it in, read from the request's <c>IWebHostEnvironment</c>. Null, with why, when a
    /// transform changes it other than by <c>RemoveAttributes(debug)</c> or setting only <c>debug</c>.
    /// </summary>
    private static (string? Expression, string? Problem) DebuggingEnabled(ProjectSnapshot project, string context)
    {
        static XElement? Compilation(XElement? config) =>
            config?.Elements().Where(e => e.Name.LocalName == "system.web").Elements().FirstOrDefault(e => e.Name.LocalName == "compilation");

        XElement? Load(string path)
        {
            try
            {
                return project.Files.TryGetValue(path, out var text) ? XDocument.Parse(text).Root : null;
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
        }

        var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
        var webConfig = project.Files.Keys.FirstOrDefault(k => k.Equals(folder + "Web.config", StringComparison.OrdinalIgnoreCase));
        var debugText = webConfig is null ? null : Compilation(Load(webConfig))?.Attribute("debug")?.Value;
        if (!bool.TryParse(debugText ?? "false", out var debug))
        {
            return (null, $"<compilation debug=\"{debugText}\">");
        }

        var changed = new List<string>();
        foreach (var (path, environment) in WebConfigToAppSettingsCodemod.Transforms(project))
        {
            if (Compilation(Load(path)) is not { } compilation)
            {
                continue;
            }

            var transform = compilation.Attributes().FirstOrDefault(a => a.Name.LocalName == "Transform")?.Value?.Replace(" ", "", StringComparison.Ordinal);
            var set = compilation.Attributes().Where(a => a.Name.NamespaceName.Length == 0).ToList();
            bool value;
            if (transform == "RemoveAttributes(debug)" && set.Count == 0)
            {
                value = false;
            }
            else if (transform == "SetAttributes" && set is [{ Name.LocalName: "debug" } attribute] && bool.TryParse(attribute.Value, out var parsed))
            {
                value = parsed;
            }
            else if (set.All(a => a.Name.LocalName != "debug") && transform is "SetAttributes" or null)
            {
                continue;
            }
            else
            {
                return (null, $"{path} changes <compilation> other than by setting or removing debug");
            }

            if (value != debug)
            {
                changed.Add(environment);
            }
        }

        if (changed.Count == 0)
        {
            return (debug ? "true" : "false", null);
        }

        var environmentService = $"{context}.RequestServices.GetRequiredService<IWebHostEnvironment>()";
        var test = string.Join(" || ", changed.Select(e => e switch
        {
            "Production" => $"{environmentService}.IsProduction()",
            "Staging" => $"{environmentService}.IsStaging()",
            "Development" => $"{environmentService}.IsDevelopment()",
            _ => $"{environmentService}.IsEnvironment({SymbolDisplay.FormatLiteral(e, quote: true)})",
        }));
        return (debug ? $"!({test})" : changed.Count == 1 ? test : $"({test})", null);
    }

    /// <summary><c>x.IsDebuggingEnabled</c> on the read <paramref name="read"/>.</summary>
    private static MemberAccessExpressionSyntax? DebuggingRead(MemberAccessExpressionSyntax read) =>
        read.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsDebuggingEnabled" } debugging && debugging.Expression == read ? debugging : null;
}
