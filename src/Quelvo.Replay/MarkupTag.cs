using System.Net;
using System.Text;

namespace Quelvo.Replay;

/// <summary>
/// The form of a markup tag that the text body comparer lines up (ADR 0036). Two tags with the same key post and render
/// the same: attribute order, quoting, the spacing before <c>/&gt;</c>, a self-closing slash on a void element, and the
/// order of <c>class</c> tokens do not change the key. Everything else does: a name, a value, an attribute or a class
/// added or removed. Character references in values and text are decoded first (ADR 0037).
/// </summary>
internal static class MarkupTag
{
    /// <summary>HTML void elements: <c>&lt;br&gt;</c>, <c>&lt;br/&gt;</c> and <c>&lt;br /&gt;</c> are the same tag.</summary>
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    /// <summary>A start tag, parsed: its name and its attributes in the order written. Value is null for a bare attribute.</summary>
    internal sealed record StartTag(string Name, IReadOnlyList<(string Name, string? Value)> Attributes, bool SelfClosing)
    {
        public string? Attribute(string name) =>
            Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    /// <summary>Starts the key of a text run, so decoded text never equals a tag's key.</summary>
    private const char TextMarker = '\u0001';

    /// <summary>
    /// The key of one markup token: the canonical form of a start tag, a text run with its character references decoded
    /// (ADR 0037), or the token itself for anything else (end tags, comments, doctypes, processing instructions, and
    /// tags this parser does not understand).
    /// </summary>
    public static string Key(string token)
    {
        if (token.Length > 0 && token[0] != '<')
        {
            // &#39;, &#x27; and ' are the same text: MVC 5 and ASP.NET Core encode with different encoders.
            return TextMarker + Collapse(WebUtility.HtmlDecode(token));
        }

        var tag = Parse(token);
        if (tag is null)
        {
            return token;
        }

        var key = new StringBuilder();
        key.Append('<').Append(tag.Name);

        // Attributes as a set: sorted by name, then by value, so order never matters but duplicates still count.
        foreach (var (name, value) in tag.Attributes
            .Select(a => (a.Name, Value: Decode(a.Name, a.Value)))
            .OrderBy(a => a.Name, StringComparer.Ordinal)
            .ThenBy(a => a.Value, StringComparer.Ordinal))
        {
            key.Append(' ').Append(name);
            if (value is not null)
            {
                key.Append("=\"").Append(value).Append('"');
            }
        }

        if (tag.SelfClosing && !VoidElements.Contains(tag.Name))
        {
            // <div/> is not <div> in XHTML or XML: the slash stays meaningful outside void elements.
            key.Append(" /");
        }

        return key.Append('>').ToString();
    }

    /// <summary>Whether a token is a hidden <c>&lt;input&gt;</c>, whose place inside its form does not change what is posted.</summary>
    public static bool IsHiddenInput(string token) =>
        Parse(token) is { } tag
        && string.Equals(tag.Name, "input", StringComparison.OrdinalIgnoreCase)
        && string.Equals(tag.Attribute("type"), "hidden", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a token is a start tag with the given name.</summary>
    public static bool IsStartTag(string token, string name) =>
        Parse(token) is { } tag && string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a token is an end tag with the given name (<c>&lt;/form&gt;</c>, <c>&lt;/FORM &gt;</c>).</summary>
    public static bool IsEndTag(string token, string name) =>
        token.Length > 3
        && token.StartsWith("</", StringComparison.Ordinal)
        && token.EndsWith('>')
        && string.Equals(token[2..^1].Trim(), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses a start tag (<c>&lt;name attr="v" attr2='v' attr3=v attr4 /&gt;</c>), or returns null for any other token
    /// or for a tag this parser does not understand, which then counts as written.
    /// </summary>
    internal static StartTag? Parse(string token)
    {
        if (token.Length < 3 || token[0] != '<' || token[^1] != '>' || !IsNameStart(token[1]))
        {
            return null;
        }

        var end = token.Length - 1;
        var i = 1;
        var name = ReadName(token, ref i, end);

        var attributes = new List<(string, string?)>();
        var selfClosing = false;
        while (true)
        {
            SkipSpace(token, ref i, end);
            if (i >= end)
            {
                break;
            }

            if (token[i] == '/')
            {
                // Only a slash right before '>' closes the tag; anywhere else the tag is not understood.
                i++;
                SkipSpace(token, ref i, end);
                if (i != end)
                {
                    return null;
                }

                selfClosing = true;
                break;
            }

            if (!IsAttributeNameChar(token[i]))
            {
                return null;
            }

            var attributeName = ReadName(token, ref i, end);
            SkipSpace(token, ref i, end);
            if (i >= end || token[i] != '=')
            {
                attributes.Add((attributeName, null));
                continue;
            }

            i++;
            SkipSpace(token, ref i, end);
            if (i >= end)
            {
                return null;
            }

            string value;
            if (token[i] is '"' or '\'')
            {
                var quote = token[i];
                var close = token.IndexOf(quote, i + 1);
                if (close < 0 || close > end)
                {
                    return null;
                }

                value = token[(i + 1)..close];
                i = close + 1;
                if (i < end && !char.IsWhiteSpace(token[i]) && token[i] != '/')
                {
                    // name="a"b: not a tag this parser understands.
                    return null;
                }
            }
            else
            {
                // Unquoted: up to whitespace or the end of the tag. A slash belongs to the value, as in HTML.
                var start = i;
                while (i < end && !char.IsWhiteSpace(token[i]))
                {
                    i++;
                }

                value = token[start..i];
            }

            attributes.Add((attributeName, value));
        }

        return new StartTag(name, attributes, selfClosing);
    }

    /// <summary>An attribute value with its character references decoded (<c>\d&amp;#x2B;</c> is <c>\d+</c>); <c>class</c> as a set of tokens.</summary>
    private static string? Decode(string name, string? value)
    {
        if (value is null)
        {
            return null;
        }

        var decoded = Collapse(WebUtility.HtmlDecode(value));
        return string.Equals(name, "class", StringComparison.OrdinalIgnoreCase) ? Classes(decoded) : decoded;
    }

    /// <summary>
    /// Whitespace runs as one space, after decoding as the tokenizer does before it: a line break written raw (MVC 5)
    /// and one written <c>&amp;#xA;</c> (ASP.NET Core) are the same layout.
    /// </summary>
    private static string Collapse(string text)
    {
        if (!text.Any(IsLayout))
        {
            return text;
        }

        var collapsed = new StringBuilder(text.Length);
        var inRun = false;
        foreach (var c in text)
        {
            if (IsLayout(c))
            {
                if (!inRun)
                {
                    collapsed.Append(' ');
                }

                inRun = true;
            }
            else
            {
                collapsed.Append(c);
                inRun = false;
            }
        }

        return collapsed.ToString();
    }

    // HTML's own whitespace; not U+00A0, so &nbsp; stays text.
    private static bool IsLayout(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static string? Classes(string? value) =>
        value is null
            ? null
            : string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static string ReadName(string token, ref int i, int end)
    {
        var start = i;
        while (i < end && IsAttributeNameChar(token[i]))
        {
            i++;
        }

        return token[start..i];
    }

    private static void SkipSpace(string token, ref int i, int end)
    {
        while (i < end && char.IsWhiteSpace(token[i]))
        {
            i++;
        }
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c);

    private static bool IsAttributeNameChar(char c) =>
        !char.IsWhiteSpace(c) && c is not ('"' or '\'' or '>' or '/' or '=' or '<');
}
