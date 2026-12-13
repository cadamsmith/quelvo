using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Drops MVC 5's <c>[AllowHtml]</c> (ADR 0159) and <c>[ValidateInput(false)]</c> (ADR 0180). It exempted a property from request validation, which rejected HTML in
/// posted values. ASP.NET Core has no request validation and no such attribute, so every property already accepts what
/// <c>[AllowHtml]</c> let through, and the attribute can only fail to compile (CS0246).
/// </summary>
/// <remarks>
/// <para>Removes <c>AllowHtml</c> or <c>AllowHtmlAttribute</c>, simple or qualified with <c>System.Web.Mvc</c>, with no
/// arguments. An attribute list that held only it goes with its line; otherwise only the attribute and its comma go.
/// A file that declares its own <c>AllowHtmlAttribute</c> class is left alone.</para>
/// <para><c>[ValidateInput(false)]</c> on an action or controller turned request validation off for it: the same answer
/// ASP.NET Core gives every request. <c>[ValidateInput(true)]</c> asked for validation ASP.NET Core does not have, and is
/// left to fail to compile, so a person sees it.</para>
/// <para>The rest of the change is not in the code: no posted value is rejected for looking like HTML any more, on any
/// property. Encoding output (Razor does by default) is what protects the pages now; the report says so through ADR
/// 0159.</para>
/// </remarks>
public sealed class AllowHtmlDropCodemod : ICodemod
{
    public string Name => "allow-html-drop";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains("AllowHtml", StringComparison.Ordinal) || file.Content.Contains("ValidateInput", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        if (root.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(c => c.Identifier.ValueText is "AllowHtmlAttribute" or "AllowHtml" or "ValidateInputAttribute" or "ValidateInput"))
        {
            return file;
        }

        var spans = new List<TextSpan>();
        foreach (var list in root.DescendantNodes().OfType<AttributeListSyntax>())
        {
            var dropped = list.Attributes.Where(IsAllowHtml).ToList();
            if (dropped.Count == 0)
            {
                continue;
            }

            if (dropped.Count == list.Attributes.Count)
            {
                spans.Add(WholeLine(content, list));
                continue;
            }

            foreach (var attribute in dropped)
            {
                var index = list.Attributes.IndexOf(attribute);
                var separators = list.Attributes.GetSeparators().ToList();
                // The attribute with the comma after it, or, for the last one, the comma before it.
                spans.Add(index < separators.Count
                    ? TextSpan.FromBounds(attribute.SpanStart, list.Attributes.GetWithSeparators()[(index * 2) + 2].SpanStart)
                    : TextSpan.FromBounds(separators[index - 1].SpanStart, attribute.Span.End));
            }
        }

        if (spans.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var span in spans.OrderByDescending(s => s.Start))
        {
            builder.Remove(span.Start, span.Length);
        }

        return file with { Content = builder.ToString() };
    }

    private static bool IsAllowHtml(AttributeSyntax attribute) => IsAllowHtmlOnly(attribute) || IsValidateInputOff(attribute);

    /// <summary><c>[ValidateInput(false)]</c>, simple or qualified with <c>System.Web.Mvc</c> (ADR 0180).</summary>
    private static bool IsValidateInputOff(AttributeSyntax attribute) =>
        attribute.ArgumentList is { Arguments: [{ NameEquals: null, NameColon: null, Expression: var value }] }
        && value.IsKind(SyntaxKind.FalseLiteralExpression)
        && Regex.Replace(attribute.Name.ToString(), @"\s+", "") is var name
        && (name is "ValidateInput" or "ValidateInputAttribute" or "System.Web.Mvc.ValidateInput" or "System.Web.Mvc.ValidateInputAttribute"
            or "global::System.Web.Mvc.ValidateInput" or "global::System.Web.Mvc.ValidateInputAttribute");

    private static bool IsAllowHtmlOnly(AttributeSyntax attribute) =>
        (attribute.ArgumentList is null || attribute.ArgumentList.Arguments.Count == 0)
        && Regex.Replace(attribute.Name.ToString(), @"\s+", "") is var name
        && (name is "AllowHtml" or "AllowHtmlAttribute" or "System.Web.Mvc.AllowHtml" or "System.Web.Mvc.AllowHtmlAttribute"
            or "global::System.Web.Mvc.AllowHtml" or "global::System.Web.Mvc.AllowHtmlAttribute");

    /// <summary>
    /// The node's whole line, line break included, when nothing else is on it; otherwise the node and the spaces after it
    /// (<c>[AllowHtml] public string Body</c>).
    /// </summary>
    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = node.Span.End;
        while (end < content.Length && content[end] is ' ' or '\t')
        {
            end++;
        }

        var lineEnd = end < content.Length && content[end] == '\r' ? end + 1 : end;
        if (string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]) && (lineEnd == content.Length || content[lineEnd] == '\n'))
        {
            return TextSpan.FromBounds(lineStart, Math.Min(lineEnd + 1, content.Length));
        }

        return TextSpan.FromBounds(node.SpanStart, end);
    }
}
