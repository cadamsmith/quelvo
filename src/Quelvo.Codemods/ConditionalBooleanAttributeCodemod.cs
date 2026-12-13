using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// In Razor views, turns a boolean attribute written as C# in a start tag, <c>&lt;option @(cond ? "selected" : "")&gt;</c>,
/// into Razor's conditional attribute <c>selected="@(cond)"</c> (ADR 0103).
/// </summary>
/// <remarks>
/// <para>ASP.NET Core's tag helpers (<c>option</c>, <c>form</c>, ...) refuse C# in an element's attribute list (RZ1031).
/// A conditional attribute whose value is a <c>bool</c> renders <c>name="name"</c> when true and is left out when false,
/// on tag-helper elements and plain ones alike, which is what the C# wrote (<c>selected</c> alone, or nothing).</para>
/// <para>Only <c>@(cond ? "name" : "")</c> is rewritten, with <c>null</c> or <c>string.Empty</c> for the empty branch and
/// either order (the other gives <c>name="@(!(cond))"</c>), where <c>name</c> is an HTML boolean attribute, the
/// expression is directly in a start tag's attribute list (not in a quoted value), and the tag has no such attribute yet.</para>
/// </remarks>
public sealed partial class ConditionalBooleanAttributeCodemod : ICodemod
{
    private static readonly HashSet<string> BooleanAttributes = new(StringComparer.Ordinal)
    {
        "selected", "checked", "disabled", "readonly", "multiple", "hidden", "required", "autofocus", "novalidate", "open",
    };

    public string Name => "conditional-boolean-attribute";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) && file.Content.Contains("@(", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var edits = new List<(int Start, int Length, string Text)>();
        foreach (Match tag in StartTag().Matches(content))
        {
            if (content.AsSpan(0, tag.Index).EndsWith("@", StringComparison.Ordinal))
            {
                continue;
            }

            var (end, expressions) = ScanTag(content, tag.Index + tag.Length);
            if (end < 0)
            {
                continue;
            }

            var tagText = content[tag.Index..end];
            foreach (var (start, length) in expressions)
            {
                var inner = content.Substring(start + 2, length - 3);
                if (SyntaxFactory.ParseExpression(inner) is not ConditionalExpressionSyntax conditional
                    || conditional.ContainsDiagnostics
                    || conditional.FullSpan.Length != inner.Length)
                {
                    continue;
                }

                var whenTrue = Literal(conditional.WhenTrue);
                var whenFalse = Literal(conditional.WhenFalse);
                var (name, negate) = (whenTrue, whenFalse) switch
                {
                    ({ } t, "") when BooleanAttributes.Contains(t) => (t, false),
                    ("", { } f) when BooleanAttributes.Contains(f) => (f, true),
                    _ => (null, false),
                };
                if (name is null || Regex.IsMatch(tagText, $@"\s{name}(\s|=|/|>)"))
                {
                    continue;
                }

                var condition = conditional.Condition.ToString();
                edits.Add((start, length, negate ? $"{name}=\"@(!({condition}))\"" : $"{name}=\"@({condition})\""));
            }
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var result = new StringBuilder(content);
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, length).Insert(start, text);
        }

        return file with { Content = result.ToString() };
    }

    /// <summary>The literal's text, <c>""</c> for an empty one, <c>null</c> or <c>string.Empty</c>; null for anything else.</summary>
    private static string? Literal(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } s => s.Token.ValueText,
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } => "",
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty", Expression: var type } when type.ToString() is "string" or "String" => "",
        ParenthesizedExpressionSyntax p => Literal(p.Expression),
        _ => null,
    };

    /// <summary>
    /// Scans a start tag's attribute list from <paramref name="position"/>: where its <c>&gt;</c> ends (−1 if it does not
    /// close cleanly), and the <c>@( … )</c> expressions that stand directly in it, as (start, length).
    /// </summary>
    private static (int End, List<(int Start, int Length)> Expressions) ScanTag(string content, int position)
    {
        var expressions = new List<(int, int)>();
        var i = position;
        while (i < content.Length)
        {
            var c = content[i];
            switch (c)
            {
                case '>':
                    return (i + 1, expressions);
                case '<':
                    return (-1, expressions);
                case '"' or '\'':
                    // A quoted value, which may hold @( … ) with quotes of its own.
                    var close = i + 1;
                    while (close < content.Length && content[close] != c)
                    {
                        close = content[close] == '@' && close + 1 < content.Length && content[close + 1] == '('
                            ? SkipParens(content, close + 1)
                            : close + 1;
                        if (close < 0)
                        {
                            return (-1, expressions);
                        }
                    }

                    i = close + 1;
                    break;
                case '@' when i + 1 < content.Length && content[i + 1] == '(':
                    var after = SkipParens(content, i + 1);
                    if (after < 0)
                    {
                        return (-1, expressions);
                    }

                    expressions.Add((i, after - i));
                    i = after;
                    break;
                case '@':
                    return (-1, expressions);
                default:
                    i++;
                    break;
            }
        }

        return (-1, expressions);
    }

    /// <summary>The position after the parenthesis that closes the one at <paramref name="open"/>, skipping C# strings and characters; −1 if none.</summary>
    private static int SkipParens(string content, int open)
    {
        var depth = 0;
        for (var i = open; i < content.Length; i++)
        {
            switch (content[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth == 0)
                    {
                        return i + 1;
                    }

                    break;
                case '"' or '\'':
                    var quote = content[i];
                    for (i++; i < content.Length && content[i] != quote; i++)
                    {
                        if (content[i] == '\\')
                        {
                            i++;
                        }
                    }

                    break;
                case '\n':
                    return -1;
            }
        }

        return -1;
    }

    [GeneratedRegex(@"<(?<name>[A-Za-z][A-Za-z0-9-]*)(?=[\s>/@])")]
    private static partial Regex StartTag();
}
