using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Names the last two arguments of <c>Html.ActionLink(text, action, null, htmlAttributes)</c>:
/// <c>routeValues: null, htmlAttributes: ...</c>.
/// </summary>
/// <remarks>
/// <para>
/// In MVC 5 the <c>null</c> is <c>routeValues</c> and the fourth argument is <c>htmlAttributes</c>.
/// ASP.NET Core also has <c>ActionLink(text, action, string controllerName, object routeValues)</c>, and <c>null</c>
/// converts better to <c>string</c>, so the call compiles, the HTML attributes become a query string, and nothing warns.
/// Named arguments select the overload MVC 5 used. Found in the eShop MVC hand migration (log entry 14, #26 rank 1).
/// </para>
/// <para>
/// Works on text, so formatting is kept: it finds <c>Html.ActionLink(</c> (receiver <c>Html</c>, <c>html</c> or
/// <c>htmlHelper</c>) in <c>.cshtml</c> and <c>.cs</c> files, parses the argument list with Roslyn, and inserts the two
/// names. It leaves alone any call that is not exactly four positional arguments with a literal <c>null</c> third,
/// and any argument list Roslyn cannot parse cleanly.
/// </para>
/// </remarks>
public sealed partial class ActionLinkNamedArgumentsCodemod : ICodemod
{
    public string Name => "actionlink-named-arguments";

    public bool CanApply(CodemodFile file) =>
        (file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
         || file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        && file.Content.Contains("ActionLink", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var insertions = FindCalls(content)
            .SelectMany(call => new[] { (call.RouteValues, "routeValues: "), (call.HtmlAttributes, "htmlAttributes: ") })
            .ToList();

        if (insertions.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var (position, text) in insertions.OrderByDescending(i => i.Item1))
        {
            builder.Insert(position, text);
        }

        return file with { Content = builder.ToString() };
    }

    /// <summary>Start positions of the calls this codemod rewrites, in a view or C# file. Used by <c>quelvo scan</c>.</summary>
    public static IEnumerable<int> FindAffectedCalls(string text) => FindCalls(text).Select(call => call.Start);

    /// <summary>
    /// True for an <c>Html.ActionLink</c> invocation (receiver <c>Html</c>, <c>html</c> or <c>htmlHelper</c>,
    /// optionally <c>this.</c>) that this codemod rewrites. For syntax trees of C# files.
    /// </summary>
    public static bool IsAffected(InvocationExpressionSyntax invocation) => IsActionLink(invocation) && NeedsNames(invocation.ArgumentList);

    /// <summary>
    /// Start positions of <c>Html.ActionLink(text, action, "Controller", x)</c> calls: four positional arguments, the third a
    /// string literal. This codemod leaves them alone. MVC 5 bound the string to <c>routeValues</c> (the <c>?Length=4</c>
    /// bug), ASP.NET Core binds it to <c>controllerName</c>; which one was meant is the owner's call (#32, scan rule QV2011).
    /// </summary>
    public static IEnumerable<int> FindControllerNameCalls(string text) =>
        FindArgumentLists(text).Where(call => IsControllerNameCall(call.Arguments)).Select(call => call.Start);

    /// <summary>The syntax-tree form of <see cref="FindControllerNameCalls"/>, for C# files.</summary>
    public static bool IsControllerNameCall(InvocationExpressionSyntax invocation) =>
        IsActionLink(invocation) && IsControllerNameCall(invocation.ArgumentList);

    private static bool IsActionLink(InvocationExpressionSyntax invocation) =>
        invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionLink" } access
        && access.Expression switch
        {
            IdentifierNameSyntax name => IsReceiver(name.Identifier.ValueText),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member => IsReceiver(member.Name.Identifier.ValueText),
            _ => false,
        };

    private static bool IsReceiver(string name) => name is "Html" or "html" or "htmlHelper";

    /// <summary>Exactly four positional arguments, the third a literal <c>null</c>.</summary>
    private static bool NeedsNames(ArgumentListSyntax argumentList) =>
        HasFourPositionalArguments(argumentList)
        && argumentList.Arguments[2].Expression.IsKind(SyntaxKind.NullLiteralExpression);

    /// <summary>Exactly four positional arguments, the third a string literal.</summary>
    private static bool IsControllerNameCall(ArgumentListSyntax argumentList) =>
        HasFourPositionalArguments(argumentList)
        && argumentList.Arguments[2].Expression.IsKind(SyntaxKind.StringLiteralExpression);

    private static bool HasFourPositionalArguments(ArgumentListSyntax argumentList) =>
        !argumentList.ContainsDiagnostics
        && argumentList.Arguments.Count == 4
        && argumentList.Arguments.All(a => a.NameColon is null && a.RefKindKeyword.IsKind(SyntaxKind.None));

    private static IEnumerable<(int Start, int RouteValues, int HtmlAttributes)> FindCalls(string text) =>
        FindArgumentLists(text)
            .Where(call => NeedsNames(call.Arguments))
            // Positions in a tree parsed from an offset are relative to that offset.
            .Select(call => (call.Start, call.OpenParen + call.Arguments.Arguments[2].SpanStart, call.OpenParen + call.Arguments.Arguments[3].SpanStart));

    /// <summary>Every <c>Html.ActionLink(</c> call in a view or C# file, with its argument list parsed from the open parenthesis.</summary>
    private static IEnumerable<(int Start, int OpenParen, ArgumentListSyntax Arguments)> FindArgumentLists(string text)
    {
        if (!text.Contains("ActionLink", StringComparison.Ordinal))
        {
            yield break;
        }

        foreach (Match match in ActionLinkCall().Matches(text))
        {
            var openParen = match.Index + match.Length - 1;
            yield return (match.Index, openParen, SyntaxFactory.ParseArgumentList(text, openParen, consumeFullText: false));
        }
    }

    // `Html.ActionLink(`, also `this.Html.`, `@Html.` and `html.`/`htmlHelper.` in helper code. Not `Ajax.ActionLink`.
    [GeneratedRegex(@"(?<!\w)(?:Html|html|htmlHelper)\s*\.\s*ActionLink\s*\(")]
    private static partial Regex ActionLinkCall();
}
