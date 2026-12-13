using System.Text.RegularExpressions;
using ViewStateReader;

namespace Quelvo.Replay;

/// <summary>
/// A recorded Web Forms postback, made sendable to one target (ADR 0193). A target whose latest form page in the
/// session carried ViewState gets the page's state fields as one set in place of the recorded ones; a target whose form
/// page had none (a rewrite) gets the post translated: Web Forms fields dropped, control-tree names cut to the control
/// id, and the session's antiforgery token added.
/// </summary>
internal static partial class WebFormsPostback
{
    private const string AntiForgeryField = "__RequestVerificationToken";

    /// <summary>Fields that carry the page's state, refreshed together from one page.</summary>
    private static readonly HashSet<string> StateFields = new(StringComparer.Ordinal)
    {
        "__VIEWSTATE", "__VIEWSTATEFIELDCOUNT", "__VIEWSTATEENCRYPTED", "__EVENTVALIDATION", "__PREVIOUSPAGE",
    };

    /// <summary>Fields only Web Forms reads, dropped from a translated postback along with the state set.</summary>
    private static readonly HashSet<string> MechanicFields = new(StringComparer.Ordinal)
    {
        "__VIEWSTATEGENERATOR", "__EVENTTARGET", "__EVENTARGUMENT", "__LASTFOCUS", "__SCROLLPOSITIONX", "__SCROLLPOSITIONY",
    };

    /// <summary>
    /// Whether a field of a posted form belongs to the page's state set: <c>__VIEWSTATE</c>, its split parts and the rest.
    /// The same set as viewstate-reader's <c>FindStateFields</c>; it goes once the library makes its check public
    /// (cadamsmith/viewstate-reader#17).
    /// </summary>
    public static bool IsStateField(string name) => StateFields.Contains(name) || ViewStatePart().IsMatch(name);

    /// <summary>Whether a decoded form body is a Web Forms postback: it has a ViewState or event-validation field.</summary>
    public static bool IsPostback(IEnumerable<string> fieldNames) =>
        fieldNames.Any(name => name is "__VIEWSTATE" or "__EVENTVALIDATION");

    /// <summary>
    /// What a page tells the session about its form, or null when the page has no <c>&lt;form&gt;</c>: whether it
    /// carried ViewState, its state fields in page order, and its antiforgery token.
    /// </summary>
    public static FormPage? ReadPage(string html)
    {
        if (html.IndexOf("<form", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return null;
        }

        // In page order, split parts apart, as they are posted back (viewstate-reader 0.2.0).
        var state = ViewStateFields.FindStateFields(html);
        var token = ViewStateFields.FindInputs(html).GetValueOrDefault(AntiForgeryField);
        return new FormPage(state.Any(field => field.Key == "__VIEWSTATE"), state, token);
    }

    /// <summary>
    /// The postback prepared for a target whose latest form page is <paramref name="page"/>, or null when it is sent as
    /// recorded (not a postback, or no form page yet). Each redacted Web Forms field that was refreshed or dropped is
    /// added to <paramref name="handled"/> as <c>form:&lt;name&gt;</c>. <paramref name="translated"/> is true when the post was
    /// translated for a rewrite, which then needs the session's cookies whatever was recorded.
    /// </summary>
    public static string? Prepare(string body, FormPage? page, ICollection<string> handled, out bool translated)
    {
        translated = false;
        var pairs = body.Split('&').Select(Pair.Parse).ToList();
        if (page is null || !IsPostback(pairs.Select(p => p.Name)))
        {
            return null;
        }

        var result = new List<string>(pairs.Count + 2);
        if (page.HasViewState)
        {
            var inserted = false;
            foreach (var pair in pairs)
            {
                if (!IsStateField(pair.Name))
                {
                    result.Add(pair.Raw);
                    continue;
                }

                Handle(handled, pair);
                if (!inserted)
                {
                    result.AddRange(page.State.Select(field => Encode(field.Key) + "=" + Encode(field.Value)));
                    inserted = true;
                }
            }

            return string.Join('&', result);
        }

        translated = true;
        foreach (var pair in pairs)
        {
            if (IsStateField(pair.Name) || MechanicFields.Contains(pair.Name))
            {
                Handle(handled, pair);
                continue;
            }

            var dollar = pair.Name.LastIndexOf('$');
            result.Add(dollar < 0 ? pair.Raw : Encode(pair.Name[(dollar + 1)..]) + pair.RawValuePart);
        }

        if (page.AntiForgeryToken is { } token && !pairs.Any(p => p.Name == AntiForgeryField))
        {
            result.Add(AntiForgeryField + "=" + Encode(token));
        }

        return string.Join('&', result);
    }

    // Like RefreshForm, only a field recorded redacted counts: the others were never missing from the recording.
    private static void Handle(ICollection<string> handled, Pair pair)
    {
        if (pair.IsRedacted && !handled.Contains("form:" + pair.Name))
        {
            handled.Add("form:" + pair.Name);
        }
    }

    private static string Encode(string text) => Uri.EscapeDataString(text);

    /// <summary>One pair of a form body: its decoded name, and the raw text so a kept pair is sent byte for byte.</summary>
    private readonly record struct Pair(string Name, string Raw, string RawValuePart)
    {
        public bool IsRedacted =>
            RawValuePart.Length > 0 && ReplaySession.FormDecode(RawValuePart[1..]) == HttpReplayRunner.RedactedValue;

        public static Pair Parse(string raw)
        {
            var equals = raw.IndexOf('=');
            return equals < 0
                ? new Pair(ReplaySession.FormDecode(raw), raw, "")
                : new Pair(ReplaySession.FormDecode(raw[..equals]), raw, raw[equals..]);
        }
    }

    [GeneratedRegex(@"^__VIEWSTATE[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ViewStatePart();
}

/// <summary>The latest page with a form that a target sent one session (ADR 0193).</summary>
internal sealed record FormPage(
    bool HasViewState, IReadOnlyList<KeyValuePair<string, string>> State, string? AntiForgeryToken);
