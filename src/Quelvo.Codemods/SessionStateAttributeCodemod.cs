using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Drops MVC 5's <c>[SessionState(SessionStateBehavior.X)]</c> from a controller (ADR 0180). ASP.NET Core has no
/// per-controller session setting: session is middleware, and it never locks, so requests of one session run in
/// parallel everywhere.
/// </summary>
/// <remarks>
/// <para>What each value did, and why dropping it is exact or is left:</para>
/// <list type="bullet">
/// <item><c>Disabled</c> ("so requests can run in parallel") and <c>ReadOnly</c> took the lock off: as ASP.NET Core
/// does. Disabled also gave the controller no session, and ReadOnly didn't save writes, so either is dropped only when
/// the class names neither <c>Session</c> nor <c>TempData</c> (MVC 5 kept TempData in session).</item>
/// <item><c>Required</c> and <c>Default</c> were the lock every controller had. ASP.NET Core takes it off everywhere;
/// that change comes with the framework, not with this attribute, and the recipe says so.</item>
/// </list>
/// <para>The attribute goes with its line when it is alone in its list. <c>using System.Web.SessionState;</c> is left
/// for <c>gone-namespace-usings</c>.</para>
/// </remarks>
public sealed class SessionStateAttributeCodemod : ICodemod
{
    public string Name => "session-state-attribute";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("SessionState", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var spans = new List<TextSpan>();
        foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            foreach (var list in type.AttributeLists)
            {
                if (list.Attributes is not [var attribute] || Behavior(attribute) is not { } behavior)
                {
                    continue;
                }

                var usesSession = type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText is "Session" or "TempData");
                if (behavior is "Disabled" or "ReadOnly" && usesSession)
                {
                    continue;
                }

                spans.Add(WholeLine(content, list));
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

    /// <summary>The <c>SessionStateBehavior</c> member of <c>[SessionState(SessionStateBehavior.X)]</c>, or null.</summary>
    private static string? Behavior(AttributeSyntax attribute) =>
        Regex.Replace(attribute.Name.ToString(), @"\s+", "") is "SessionState" or "SessionStateAttribute" or "System.Web.SessionState.SessionState"
            or "System.Web.SessionState.SessionStateAttribute" or "global::System.Web.SessionState.SessionState" or "global::System.Web.SessionState.SessionStateAttribute"
        && attribute.ArgumentList is { Arguments: [{ NameEquals: null, NameColon: null, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var value } access }] }
        && access.Expression.ToString().Replace(" ", "", StringComparison.Ordinal) is "SessionStateBehavior" or "System.Web.SessionState.SessionStateBehavior"
        && value is "Default" or "Required" or "ReadOnly" or "Disabled"
            ? value
            : null;

    /// <summary>The attribute list's whole line, line break included, when nothing else is on it; otherwise the list and the spaces after it.</summary>
    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = node.Span.End;
        while (end < content.Length && content[end] is ' ' or '\t')
        {
            end++;
        }

        // A trailing // comment on the same line goes with it ("//Disabled so requests can run in parallel").
        if (end + 1 < content.Length && content[end] == '/' && content[end + 1] == '/')
        {
            var newline = content.IndexOf('\n', end);
            end = newline < 0 ? content.Length : (newline > 0 && content[newline - 1] == '\r' ? newline - 1 : newline);
        }

        var lineEnd = end < content.Length && content[end] == '\r' ? end + 1 : end;
        if (string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]) && (lineEnd == content.Length || content[lineEnd] == '\n'))
        {
            return TextSpan.FromBounds(lineStart, Math.Min(lineEnd + 1, content.Length));
        }

        return TextSpan.FromBounds(node.SpanStart, end);
    }
}
