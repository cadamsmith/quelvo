using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Rewrites <c>@Html.Partial(...)</c> to <c>@await Html.PartialAsync(...)</c> and the statement
/// <c>Html.RenderPartial(...);</c> to <c>await Html.RenderPartialAsync(...);</c> in Razor views.
/// </summary>
/// <remarks>
/// <para>
/// ASP.NET Core still has the synchronous helpers, but flags them with <c>MVC1000</c> (deadlock risk), an error under
/// warnings as errors. The async overloads take the same arguments. Found in the eShop MVC hand migration (log entry 11,
/// #26 rank 9), which used <c>PartialAsync</c>, not the <c>&lt;partial&gt;</c> tag helper. ADR 0045.
/// </para>
/// <para>
/// Works on text, so formatting is kept; the argument list is parsed with Roslyn. Only two shapes are rewritten,
/// where adding <c>await</c> cannot change what the expression binds to:
/// <c>@Html.Partial(...)</c> as a whole implicit expression (a real <c>@</c> transition, not <c>@@</c> or an e-mail
/// address, and not followed by a member access or index), and <c>Html.RenderPartial(...);</c> as a whole statement
/// (after <c>{</c>, <c>;</c> or <c>}</c>). Everything else is left for <c>MVC1000</c> to report:
/// <c>@(Html.Partial(...))</c>, <c>Html.Partial</c> inside a larger expression, calls Roslyn cannot parse cleanly,
/// calls inside <c>@functions</c> or <c>@helper</c> blocks (their methods are not async), and <c>.cs</c> files.
/// </para>
/// </remarks>
public sealed partial class PartialAsyncCodemod : ICodemod
{
    public string Name => "html-partial-async";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("Partial", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var excluded = SyncBlocks(content);
        var insertions = new List<(int Position, string Text)>();

        foreach (Match match in PartialCall().Matches(content))
        {
            if (IsExcluded(excluded, match.Index) || ParseCall(content, match) is not { } closeParen)
            {
                continue;
            }

            if (match.Groups["at"].Success)
            {
                if (match.Groups["method"].Value == "Partial" && !ContinuesExpression(content, closeParen))
                {
                    insertions.Add((match.Groups["receiver"].Index, "await "));
                    insertions.Add((match.Groups["method"].Index + match.Groups["method"].Length, "Async"));
                }
            }
            else if (match.Groups["method"].Value == "RenderPartial" && IsStatementStart(content, match.Index)
                     && NextNonWhitespace(content, closeParen) == ';')
            {
                insertions.Add((match.Index, "await "));
                insertions.Add((match.Groups["method"].Index + match.Groups["method"].Length, "Async"));
            }
        }

        if (insertions.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var (position, text) in insertions.OrderByDescending(i => i.Position))
        {
            builder.Insert(position, text);
        }

        return file with { Content = builder.ToString() };
    }

    /// <summary>The position just after the call's closing parenthesis, or null when the argument list does not parse cleanly.</summary>
    private static int? ParseCall(string text, Match match)
    {
        var openParen = match.Index + match.Length - 1;
        var arguments = SyntaxFactory.ParseArgumentList(text, openParen, consumeFullText: false);
        if (arguments.ContainsDiagnostics || arguments.CloseParenToken.IsMissing)
        {
            return null;
        }

        // Positions in a tree parsed from an offset are relative to that offset.
        return openParen + arguments.CloseParenToken.Span.End;
    }

    /// <summary>
    /// True when Razor would carry the implicit expression on past the call (<c>.Name</c>, <c>[</c>, <c>?.</c>, <c>?[</c>),
    /// so <c>await</c> would apply to the whole chain.
    /// </summary>
    private static bool ContinuesExpression(string text, int position)
    {
        char At(int i) => i < text.Length ? text[i] : '\0';

        return At(position) switch
        {
            '[' => true,
            '.' => IsIdentifierStart(At(position + 1)),
            '?' => At(position + 1) is '.' or '[',
            _ => false,
        };
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>True when the previous non-whitespace character ends a statement or opens a block.</summary>
    private static bool IsStatementStart(string text, int position)
    {
        var i = position - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        return i >= 0 && text[i] is '{' or ';' or '}';
    }

    private static char NextNonWhitespace(string text, int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }

        return position < text.Length ? text[position] : '\0';
    }

    /// <summary>
    /// The spans of <c>@functions { ... }</c> and <c>@helper Name(...) { ... }</c> blocks, whose methods cannot
    /// <c>await</c>. Braces are counted without regard to strings, which only makes a block end early or late.
    /// </summary>
    private static List<(int Start, int End)> SyncBlocks(string text)
    {
        var blocks = new List<(int Start, int End)>();
        foreach (Match match in SyncBlockStart().Matches(text))
        {
            var open = text.IndexOf('{', match.Index + match.Length);
            if (open < 0)
            {
                continue;
            }

            var depth = 0;
            var end = text.Length;
            for (var i = open; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    depth++;
                }
                else if (text[i] == '}' && --depth == 0)
                {
                    end = i;
                    break;
                }
            }

            blocks.Add((match.Index, end));
        }

        return blocks;
    }

    private static bool IsExcluded(List<(int Start, int End)> blocks, int position) =>
        blocks.Exists(b => position >= b.Start && position <= b.End);

    // `@Html.Partial(` (a real transition: not `@@`, not an e-mail address) or `Html.RenderPartial(` without `@`.
    // `PartialAsync(` and `RenderPartialAsync(` do not match, so a second run finds nothing.
    [GeneratedRegex(@"(?:(?<![\w@])(?<at>@)|(?<![\w.@]))(?<receiver>Html)\s*\.\s*(?<method>Partial|RenderPartial)\s*\(")]
    private static partial Regex PartialCall();

    [GeneratedRegex(@"(?<![\w@])@(?:functions\b|helper\s)")]
    private static partial Regex SyncBlockStart();
}
