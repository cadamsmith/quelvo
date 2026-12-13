using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's <c>[OutputCache]</c> becomes <c>[ResponseCache]</c> with the browser-caching headers it sent (ADR 0184). The
/// server-side copy MVC 5 also kept is not carried over: the owner's choice, and what UC Davis Purchasing's own team did
/// in their .NET 6 port.
/// </summary>
/// <remarks>
/// <para>By <c>Location</c>, what MVC 5 sent and what is written:</para>
/// <list type="bullet">
/// <item><c>Any</c> (the default) or <c>Downstream</c>: <c>public, max-age=N</c> → <c>[ResponseCache(Duration = N)]</c>.</item>
/// <item><c>Client</c> or <c>ServerAndClient</c>: <c>private, max-age=N</c> → <c>Location = ResponseCacheLocation.Client</c>.</item>
/// <item><c>Server</c> or <c>None</c>: <c>no-cache</c> → <c>Location = ResponseCacheLocation.None</c>.</item>
/// </list>
/// <para><c>NoStore</c> and <c>VaryByHeader</c> keep their names (both set response headers), and so does <c>Order</c>,
/// the filter's order. <c>VaryByParam</c> keyed
/// the server's copy only, and goes. Left: <c>CacheProfile</c>, <c>SqlDependency</c>, <c>VaryByCustom</c>,
/// <c>VaryByContentEncoding</c>, positional arguments, and a cacheable one with no <c>Duration</c> (ASP.NET Core refuses
/// it at startup). <c>using System.Web.UI;</c> goes when the file names no other type of that namespace.</para>
/// </remarks>
public sealed partial class OutputCacheResponseCacheCodemod : ICodemod
{
    /// <summary>System.Web.UI types a non-Web-Forms file could still name; with none of them, the using was for OutputCacheLocation.</summary>
    private static readonly HashSet<string> WebUiTypes = new(StringComparer.Ordinal)
    {
        "Page", "Control", "UserControl", "MasterPage", "HtmlTextWriter", "ScriptManager", "ITemplate", "StateBag",
        "ClientScriptManager", "LiteralControl", "PostBackOptions", "ControlCollection", "HtmlTextWriterTag", "HtmlTextWriterAttribute",
        "IPostBackEventHandler", "INamingContainer", "WebResourceAttribute", "DataBinder", "ObjectStateFormatter", "LosFormatter",
    };

    public string Name => "output-cache-response-cache";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("OutputCache", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>().Where(a => IsOutputCache(a.Name)))
        {
            if (Translate(attribute) is { } replacement)
            {
                edits.Add((attribute.Span, replacement));
            }
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var stillWebUi = root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(i => WebUiTypes.Contains(i.Identifier.ValueText) && !edits.Any(e => e.Span.Contains(i.Span)));
        if (!stillWebUi && root.DescendantNodes().OfType<UsingDirectiveSyntax>().FirstOrDefault(u => u.Name?.ToString() == "System.Web.UI") is { } webUi)
        {
            edits.Add((WholeLine(content, webUi), ""));
        }

        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), ["Microsoft.AspNetCore.Mvc"]) is { } usings)
        {
            edits.Add(usings);
        }

        return file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    /// <summary>The <c>ResponseCache(...)</c> text for an <c>OutputCache(...)</c>, or null to leave it.</summary>
    private static string? Translate(AttributeSyntax attribute)
    {
        var arguments = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var argument in attribute.ArgumentList?.Arguments ?? [])
        {
            if (argument.NameEquals?.Name.Identifier.ValueText is not { } name)
            {
                return null;
            }

            arguments[name] = argument.Expression;
        }

        if (arguments.Keys.Any(k => k is not ("Duration" or "Location" or "NoStore" or "VaryByParam" or "VaryByHeader" or "Order")))
        {
            return null;
        }

        var location = arguments.TryGetValue("Location", out var value)
            ? value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } access && access.Expression.ToString().EndsWith("OutputCacheLocation", StringComparison.Ordinal)
                ? member
                : null
            : "Any";
        var mapped = location switch
        {
            "Any" or "Downstream" => "",
            "Client" or "ServerAndClient" => "ResponseCacheLocation.Client",
            "Server" or "None" => "ResponseCacheLocation.None",
            _ => null,
        };
        if (mapped is null)
        {
            return null;
        }

        var noStore = arguments.TryGetValue("NoStore", out var store) && store.IsKind(SyntaxKind.TrueLiteralExpression);
        if (arguments.ContainsKey("NoStore") && !noStore && !store!.IsKind(SyntaxKind.FalseLiteralExpression))
        {
            return null;
        }

        // ASP.NET Core requires a Duration unless the response is not stored or not cached.
        var cached = !noStore && mapped != "ResponseCacheLocation.None";
        if (cached && !arguments.ContainsKey("Duration"))
        {
            return null;
        }

        var parts = new List<string>();
        if (cached)
        {
            parts.Add($"Duration = {arguments["Duration"]}");
        }

        if (mapped.Length > 0)
        {
            parts.Add($"Location = {mapped}");
        }

        if (noStore)
        {
            parts.Add("NoStore = true");
        }

        if (arguments.TryGetValue("VaryByHeader", out var header))
        {
            parts.Add($"VaryByHeader = {header}");
        }

        if (arguments.TryGetValue("Order", out var order))
        {
            parts.Add($"Order = {order}");
        }

        return $"ResponseCache({string.Join(", ", parts)})";
    }

    private static bool IsOutputCache(NameSyntax name) =>
        Regex.Replace(name.ToString(), @"\s+", "").Replace("global::", "", StringComparison.Ordinal)
            is "OutputCache" or "OutputCacheAttribute" or "System.Web.Mvc.OutputCache" or "System.Web.Mvc.OutputCacheAttribute";

    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        return TextSpan.FromBounds(start, end < 0 ? content.Length : end + 1);
    }
}
