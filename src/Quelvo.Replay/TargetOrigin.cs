using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// Replaces a target's own origin (<c>scheme://host:port</c>, as its base URL gives it) with <c>&lt;target&gt;</c> in
/// its own responses (#65, ADR 0033). The two targets run on different hosts or ports, and an app that prints absolute
/// URLs to itself (<c>&lt;img src="http://localhost:8085/items/1/pic"&gt;</c>) is right to differ there. Only each
/// target's own origin is replaced, so a migrated page that points at the legacy host, or anywhere else, still differs.
/// </summary>
internal sealed class TargetOrigin
{
    public const string Placeholder = "<target>";

    private readonly Regex pattern;

    private TargetOrigin(Uri baseAddress)
    {
        var scheme = Regex.Escape(baseAddress.Scheme);
        var authority = Regex.Escape(baseAddress.Host)
            + (baseAddress.IsDefaultPort ? "" : "(?::|%3A)" + baseAddress.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // http://host:port, its JSON-escaped form http:\/\/host:port, its URL-encoded form http%3A%2F%2Fhost%3Aport (a
        // return URL in a query string, ADR 0054), and protocol-relative //host:port. Not followed by more of a host or
        // port, so http://localhost:80851 and http://localhost.example are left alone.
        // A user before the host (http://admin@host:port, a clone URL) stays, before the placeholder: admin@<target>.
        pattern = new Regex(
            $@"(?:{scheme}(?::|%3A))?(?://|\\/\\/|%2F%2F)(?<user>[A-Za-z0-9._~!$&+,;=-]+(?::[A-Za-z0-9._~!$&+,;=%-]*)?(?:@|%40))?{authority}(?![A-Za-z0-9.:-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));
    }

    public static TargetOrigin? For(Uri? baseAddress) =>
        baseAddress is { IsAbsoluteUri: true } && (baseAddress.Scheme == Uri.UriSchemeHttp || baseAddress.Scheme == Uri.UriSchemeHttps)
            ? new TargetOrigin(baseAddress)
            : null;

    public string Rewrite(string content) => pattern.Replace(content, match => match.Groups["user"].Value + Placeholder);

    /// <summary>The snapshot with the origin replaced in its body and every header value.</summary>
    public ResponseSnapshot Rewrite(ResponseSnapshot snapshot)
    {
        var headers = new Dictionary<string, string>(snapshot.Headers.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in snapshot.Headers)
        {
            headers[name] = Rewrite(value);
        }

        return snapshot with { Headers = headers, Body = snapshot.Body is null ? null : Rewrite(snapshot.Body) };
    }
}
