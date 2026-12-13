using System.Text;
using System.Text.RegularExpressions;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>
/// Markup a browser renders the same way (ADR 0194): an end tag with no open element of its name, which the HTML parser
/// drops, and whitespace around a <c>&lt;title&gt;</c>'s text, which it collapses. The contents of scripts, styles,
/// text areas and comments are left as they are.
/// </summary>
public sealed partial class BrowserEquivalentHtmlNormalizer : INoiseNormalizer
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "image", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    public string Name => "browser-html";

    public string Normalize(string content)
    {
        if (!HtmlPage.LooksLikeHtml(content))
        {
            return content;
        }

        content = Title().Replace(content, m => m.Groups["open"].Value + Whitespace().Replace(m.Groups["text"].Value, " ").Trim() + m.Groups["close"].Value);
        return DropStrayEndTags(content);
    }

    private static string DropStrayEndTags(string content)
    {
        var open = new List<string>();
        var result = new StringBuilder(content.Length);
        var last = 0;
        foreach (Match token in Token().Matches(content))
        {
            if (token.Groups["end"].Success)
            {
                var name = token.Groups["end"].Value;
                var index = open.FindLastIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    result.Append(content, last, token.Index - last);
                    last = token.Index + token.Length;
                    continue;
                }

                open.RemoveRange(index, open.Count - index);
            }
            else if (token.Groups["start"].Success && !token.Groups["selfclosing"].Success
                     && !VoidElements.Contains(token.Groups["start"].Value))
            {
                open.Add(token.Groups["start"].Value);
            }
        }

        return last == 0 ? content : result.Append(content, last, content.Length - last).ToString();
    }

    [GeneratedRegex(@"(?<open><title\b[^>]*>)(?<text>[^<]*)(?<close></title\s*>)", RegexOptions.IgnoreCase)]
    private static partial Regex Title();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // Comments and raw-text elements are matched whole, so the tags inside them are never counted.
    [GeneratedRegex(
        @"<!--.*?-->|<(?<raw>script|style|textarea)\b[^>]*>.*?</\k<raw>\s*>|</(?<end>[a-zA-Z][\w:-]*)\s*>|<(?<start>[a-zA-Z][\w:-]*)\b(?:[^>""']|""[^""]*""|'[^']*')*?(?<selfclosing>/)?>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Token();
}

/// <summary>
/// What Web Forms adds to a page so its controls can post back, which a rewrite replaces (ADR 0194, ADR 0015): the one
/// server <c>&lt;form&gt;</c> around the page, the ASP.NET AJAX and WebForms scripts and the inline postback scripts, and
/// on buttons the generated name and the <c>WebForm_DoPostBackWithOptions</c> click handler. Only on a Web Forms page;
/// forms a rewrite adds stay, so a missing or extra form is still a difference.
/// </summary>
public sealed partial class WebFormsPlumbingNormalizer : INoiseNormalizer
{
    public string Name => "webforms-plumbing";

    public string Normalize(string content)
    {
        if (!HtmlPage.IsWebFormsPage(content))
        {
            return content;
        }

        content = ScriptElement().Replace(content, m => IsPlumbingScript(m.Value) ? "" : m.Value);
        content = RemoveServerForm(content);
        return SubmitTag().Replace(content, m =>
        {
            var tag = PostBackClick().Replace(m.Value, "");
            return GeneratedName().Replace(tag, "");
        });
    }

    /// <summary>Whether a <c>&lt;script&gt;</c> element is Web Forms' own: its bundles and handlers, or an inline postback script.</summary>
    internal static bool IsPlumbingScript(string script) => PlumbingScript().IsMatch(script);

    // The server form is the one that holds __VIEWSTATE. HTML forms cannot nest, so its end is the next </form>.
    private static string RemoveServerForm(string content)
    {
        var state = content.IndexOf("__VIEWSTATE", StringComparison.Ordinal);
        if (state < 0)
        {
            return content;
        }

        var start = content.LastIndexOf("<form", state, StringComparison.OrdinalIgnoreCase);
        var startEnd = start < 0 ? -1 : content.IndexOf('>', start);
        var end = content.IndexOf("</form", state, StringComparison.OrdinalIgnoreCase);
        var endEnd = end < 0 ? -1 : content.IndexOf('>', end);
        if (startEnd < 0 || endEnd < 0 || startEnd > state)
        {
            return content;
        }

        return string.Concat(content.AsSpan(0, start), content.AsSpan(startEnd + 1, end - startEnd - 1), content.AsSpan(endEnd + 1));
    }

    [GeneratedRegex(@"<script\b[^>]*>.*?</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptElement();

    [GeneratedRegex(
        @"\ssrc\s*=\s*[""'][^""']*(?:/bundles/MsAjaxJs|/bundles/WebFormsJs|WebResource\.axd|ScriptResource\.axd)|__doPostBack|WebForm_|Sys\.WebForms|Sys\.Application|Page_Validators|ValidatorOnSubmit",
        RegexOptions.IgnoreCase)]
    private static partial Regex PlumbingScript();

    [GeneratedRegex(@"<input\b[^>]*\stype\s*=\s*[""']?(?:submit|button|image)[""']?[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SubmitTag();

    [GeneratedRegex(@"\sonclick\s*=\s*""javascript:WebForm_DoPostBackWithOptions\([^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex PostBackClick();

    // A button without an ID posts under a name Web Forms generates: ctl00$MainContent$ctl07.
    [GeneratedRegex(@"\sname\s*=\s*""(?:[^""$]*\$)*ctl[0-9]+""", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedName();
}

/// <summary>
/// Control names and ids (ADR 0194). On a Web Forms page, a control-tree name (<c>ctl00$MainContent$Name</c>) is cut to
/// the control id, which is how replay posts it to a rewrite (ADR 0193), and an id Web Forms generated from its naming
/// containers (<c>MainContent_Name</c>, <c>MainContent_ctl01</c>) is removed. On every page, an id equal to its element's
/// name is removed, so a rewrite's <c>name="Name" id="Name"</c> pairs with it. An id that the recording's own scripts or
/// styles refer to (<c>#MainContent_Name</c>, or the id in quotes) is kept, so a script that looked an element up by it
/// still shows the rename.
/// </summary>
public sealed partial class WebFormsControlIdNormalizer : INoiseNormalizer
{
    private readonly IReadOnlyList<string> clientIdPrefixes;
    private readonly string referencedText;

    /// <param name="clientIdPrefixes">The naming-container prefixes of the app's generated ids, such as <c>MainContent_</c>.</param>
    /// <param name="referencedText">The app's own scripts and styles: an id found in them is never removed.</param>
    public WebFormsControlIdNormalizer(IReadOnlyList<string>? clientIdPrefixes = null, string? referencedText = null)
    {
        this.clientIdPrefixes = clientIdPrefixes ?? [];
        this.referencedText = referencedText ?? "";
    }

    public string Name => "webforms-control-ids";

    public IReadOnlyList<string> ClientIdPrefixes => clientIdPrefixes;

    /// <summary>
    /// Learns from the recording's Web Forms pages: the prefixes of the ids Web Forms generated (an id that ends with
    /// <c>_</c> and the control id of its element's control-tree name), and the text of the app's own scripts and styles,
    /// leaving out Web Forms' plumbing scripts.
    /// </summary>
    public static WebFormsControlIdNormalizer FromRecording(IEnumerable<RecordedExchange> recording)
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        var referenced = new StringBuilder();
        foreach (var exchange in recording)
        {
            var body = exchange.Response.Body;
            if (body is null)
            {
                continue;
            }

            var type = exchange.Response.Headers.GetValueOrDefault("Content-Type") ?? "";
            if (type.Contains("javascript", StringComparison.OrdinalIgnoreCase) || type.Contains("css", StringComparison.OrdinalIgnoreCase))
            {
                if (!WebFormsPlumbingNormalizer.IsPlumbingScript($"<script src=\"{exchange.Request.PathAndQuery}\">"))
                {
                    referenced.Append(body).Append('\n');
                }

                continue;
            }

            if (!HtmlPage.LooksLikeHtml(body))
            {
                continue;
            }

            foreach (Match inline in InlineScriptOrStyle().Matches(body))
            {
                if (!WebFormsPlumbingNormalizer.IsPlumbingScript(inline.Value))
                {
                    referenced.Append(inline.Groups["text"].Value).Append('\n');
                }
            }

            if (HtmlPage.IsWebFormsPage(body))
            {
                foreach (Match tag in NamedTag().Matches(body))
                {
                    var (name, id) = (Attribute(tag.Value, "name"), Attribute(tag.Value, "id"));
                    var dollar = name?.LastIndexOf('$') ?? -1;
                    if (name is null || id is null || dollar < 0)
                    {
                        continue;
                    }

                    var control = name[(dollar + 1)..];
                    if (id.Length > control.Length + 1 && id.EndsWith("_" + control, StringComparison.Ordinal))
                    {
                        prefixes.Add(id[..^control.Length]);
                    }
                }
            }
        }

        return new WebFormsControlIdNormalizer(prefixes.Order(StringComparer.Ordinal).ToList(), referenced.ToString());
    }

    public string Normalize(string content)
    {
        if (!HtmlPage.LooksLikeHtml(content))
        {
            return content;
        }

        var webForms = HtmlPage.IsWebFormsPage(content);
        return StartTag().Replace(content, tag =>
        {
            var text = tag.Value;
            if (webForms)
            {
                text = TreeName().Replace(text, m => m.Groups["prefix"].Value + m.Groups["control"].Value + m.Groups["quote"].Value);
            }

            var id = Attribute(text, "id");
            if (id is null || Referenced(id))
            {
                return text;
            }

            var generated = webForms && clientIdPrefixes.Any(p => id.StartsWith(p, StringComparison.Ordinal) && id.Length > p.Length);
            return generated || id == Attribute(text, "name") ? IdAttribute().Replace(text, "", 1) : text;
        });
    }

    // How a script or style refers to an element: a #id selector, or the id as a string ('Price', "Price").
    private bool Referenced(string id)
    {
        if (referencedText.Length == 0)
        {
            return false;
        }

        var escaped = Regex.Escape(id);
        return Regex.IsMatch(
            referencedText, $@"#{escaped}(?![\w-])|(?<q>[""']){escaped}\k<q>", RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    private static string? Attribute(string tag, string name)
    {
        var match = AnyAttribute().Matches(tag).FirstOrDefault(m => string.Equals(m.Groups["attr"].Value, name, StringComparison.OrdinalIgnoreCase));
        return match?.Groups["v"].Value;
    }

    [GeneratedRegex(@"<[a-zA-Z][\w:-]*\b(?:[^>""']|""[^""]*""|'[^']*')*>")]
    private static partial Regex StartTag();

    [GeneratedRegex(@"<[a-zA-Z][\w:-]*\b[^>]*\sname\s*=\s*""[^""]*\$[^""]*""[^>]*>")]
    private static partial Regex NamedTag();

    [GeneratedRegex(@"(?<prefix>\sname\s*=\s*"")[^""]*\$(?<control>[^""$]*)(?<quote>"")", RegexOptions.IgnoreCase)]
    private static partial Regex TreeName();

    [GeneratedRegex(@"\sid\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex IdAttribute();

    [GeneratedRegex(@"(?<![\w-])(?<attr>[a-zA-Z][\w-]*)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s""'>]+))")]
    private static partial Regex AnyAttribute();

    [GeneratedRegex(@"<(?<tag>script|style)\b[^>]*>(?<text>.*?)</\k<tag>\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex InlineScriptOrStyle();
}

/// <summary>
/// The ASP.NET error page ("Server Error in '/' Application."), from System.Web or a rewrite that imitates it, reduced to
/// the exception's type (ADR 0194). Its markup and the wording of a framework's message differ between versions; the
/// status is compared separately.
/// </summary>
public sealed partial class AspNetErrorPageNormalizer : INoiseNormalizer
{
    public string Name => "aspnet-error-page";

    public string Normalize(string content)
    {
        if (!content.Contains("Server Error in '", StringComparison.Ordinal) || ExceptionType().Match(content) is not { Success: true } match)
        {
            return content;
        }

        return $"<ASP.NET error page: {match.Groups["type"].Value}>";
    }

    [GeneratedRegex(@"Exception Details:\s*(?:</b>)?\s*(?<type>[A-Za-z_][\w.`]*)")]
    private static partial Regex ExceptionType();
}

internal static class HtmlPage
{
    public static bool LooksLikeHtml(string content) =>
        content.Contains("<html", StringComparison.OrdinalIgnoreCase) || content.Contains("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase);

    /// <summary>A page Web Forms rendered: it carries ViewState or the postback script.</summary>
    public static bool IsWebFormsPage(string content) =>
        content.Contains("__VIEWSTATE", StringComparison.Ordinal) || content.Contains("__doPostBack", StringComparison.Ordinal);
}
