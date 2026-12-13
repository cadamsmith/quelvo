using System.Net;
using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// What one recorded browser session holds during one replay pass (ADR 0030): the cookies the target set for it, and
/// the latest value each refreshed form field had in a page the target sent it, and its latest form page (ADR 0193). Never shared between targets or passes.
/// </summary>
internal sealed partial class ReplaySession
{
    private readonly CookieContainer cookies = new();
    private readonly Dictionary<string, string> fields = new(StringComparer.Ordinal);

    /// <summary>The <c>Cookie</c> header this session sends to <paramref name="uri"/>, or null when it has none.</summary>
    public string? CookieHeader(Uri uri)
    {
        var header = cookies.GetCookieHeader(uri);
        return header.Length == 0 ? null : header;
    }

    /// <summary>
    /// The <see cref="SignInUser.UserKey"/> this session is signed in as on its target in this pass, or null when it is
    /// anonymous or signed in as a user replay has no account for (ADR 0038).
    /// </summary>
    public string? SignedInAs { get; set; }

    /// <summary>
    /// The latest page with a form that the target sent this session: whether it carried ViewState, its state fields and
    /// its antiforgery token (ADR 0193). Null until one comes.
    /// </summary>
    public FormPage? LatestForm { get; private set; }

    /// <summary>The latest value the target gave <paramref name="field"/> in a page for this session, or null.</summary>
    public string? Field(string field) => fields.GetValueOrDefault(field);

    /// <summary>
    /// Takes in what a response gave this session: its cookies, the values of the refreshed fields, and, when it is an
    /// HTML page (<paramref name="isPage"/>), its form (ADR 0193). A script or JSON body that mentions a form never
    /// counts as the session's form page.
    /// </summary>
    public void Absorb(Uri uri, IEnumerable<string> setCookies, string? body, IEnumerable<string> refreshedFields, bool isPage = false)
    {
        foreach (var setCookie in setCookies)
        {
            try
            {
                cookies.SetCookies(uri, setCookie);
            }
            catch (CookieException)
            {
                // A cookie the container will not take (another domain, a malformed value) is left out, as a browser would.
            }
        }

        if (body is null)
        {
            return;
        }

        if (isPage && WebFormsPostback.ReadPage(body) is { } page)
        {
            LatestForm = page;
        }

        foreach (var field in refreshedFields)
        {
            if (body.Contains(field, StringComparison.Ordinal) && FindInputValue(body, field) is { } value)
            {
                fields[field] = value;
            }
        }
    }

    /// <summary>
    /// Replaces the redacted value of each form field that <paramref name="freshValue"/> knows with that value, and adds
    /// <c>form:&lt;name&gt;</c> to <paramref name="refreshed"/> for each. Every other pair is kept byte for byte. Returns
    /// <paramref name="body"/> itself when nothing changed.
    /// </summary>
    public static string RefreshForm(string body, Func<string, string?> freshValue, ICollection<string> refreshed)
    {
        var pairs = body.Split('&');
        var changed = false;
        for (var i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            var equals = pair.IndexOf('=');
            if (equals < 0 || FormDecode(pair[(equals + 1)..]) != HttpReplayRunner.RedactedValue)
            {
                continue;
            }

            var name = FormDecode(pair[..equals]);
            if (freshValue(name) is not { } value)
            {
                continue;
            }

            pairs[i] = pair[..(equals + 1)] + Uri.EscapeDataString(value);
            changed = true;
            if (!refreshed.Contains("form:" + name))
            {
                refreshed.Add("form:" + name);
            }
        }

        return changed ? string.Join('&', pairs) : body;
    }

    /// <summary>
    /// The value of the first <c>&lt;input&gt;</c> in <paramref name="html"/> whose name is <paramref name="name"/>,
    /// HTML-decoded, or null when there is none. Attribute order and quoting do not matter.
    /// </summary>
    public static string? FindInputValue(string html, string name)
    {
        try
        {
            foreach (Match input in InputTag().Matches(html))
            {
                var (inputName, value, _) = ReadInput(input.Value);
                if (inputName == name && value is not null)
                {
                    return value;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A page the patterns cannot get through in time gives no value; the field stays redacted.
        }

        return null;
    }

    /// <summary>
    /// Every <c>&lt;input type="hidden"&gt;</c> in <paramref name="html"/> that has a name, in page order, with its
    /// HTML-decoded value (empty when it has none). Empty when the page cannot be read in time.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> HiddenInputs(string html)
    {
        var inputs = new List<KeyValuePair<string, string>>();
        try
        {
            foreach (Match input in InputTag().Matches(html))
            {
                var (name, value, type) = ReadInput(input.Value);
                if (name is { Length: > 0 } && string.Equals(type, "hidden", StringComparison.OrdinalIgnoreCase))
                {
                    inputs.Add(new KeyValuePair<string, string>(name, value ?? ""));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return [];
        }

        return inputs;
    }

    // The first name, value and type attribute of one input tag, HTML-decoded.
    private static (string? Name, string? Value, string? Type) ReadInput(string tag)
    {
        string? name = null;
        string? value = null;
        string? type = null;
        foreach (Match attribute in Attribute().Matches(tag))
        {
            var text = WebUtility.HtmlDecode(attribute.Groups["v"].Value);
            switch (attribute.Groups["attr"].Value.ToLowerInvariant())
            {
                case "name":
                    name ??= text;
                    break;
                case "value":
                    value ??= text;
                    break;
                default:
                    type ??= text;
                    break;
            }
        }

        return (name, value, type);
    }

    /// <summary>Decodes one name or value of a form body (<c>+</c> is a space).</summary>
    internal static string FormDecode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex InputTag();

    // `name`, `value` or `type`, not part of a longer attribute name such as `data-name`.
    [GeneratedRegex(
        @"(?<![\w-])(?<attr>name|value|type)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s""'>]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex Attribute();
}
