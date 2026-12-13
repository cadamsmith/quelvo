using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>Compares response headers (ADR 0028).</summary>
internal static partial class HeaderComparer
{
    /// <summary>Set per connection or per message, or covered by the body comparison. Never compared.</summary>
    public static readonly IReadOnlySet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Date", "Connection", "Keep-Alive", "Transfer-Encoding", "Content-Length", "Age", "Via",
    };

    /// <summary>
    /// Say which server, framework or request produced the response, or carry a date or validator that changes from
    /// run to run. Differences are listed, as harmless.
    /// </summary>
    public static readonly IReadOnlySet<string> Harmless = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Server", "X-Powered-By", "X-AspNet-Version", "X-AspNetMvc-Version", "X-SourceFiles", "ETag", "Last-Modified",
        "Expires", "Request-Context", "Request-Id", "X-Request-Id", "X-Correlation-Id", "traceparent", "tracestate",
        // Whether the server would answer a Range request. Replay sends the recorded requests, and their bodies are
        // compared (ADR 0131).
        "Accept-Ranges",
    };

    /// <summary>The redirect statuses whose body a browser never shows: it follows <c>Location</c> instead (ADR 0131).</summary>
    private static readonly HashSet<int> RedirectStatuses = [301, 302, 303, 307, 308];

    /// <summary>Charsets that read ASCII bytes as ASCII, so an ASCII body means the same with or without them.</summary>
    private static readonly HashSet<string> AsciiCompatibleCharsets = new(StringComparer.OrdinalIgnoreCase)
    {
        "utf-8", "us-ascii", "iso-8859-1", "windows-1252",
    };

    /// <summary>Comma-separated lists whose order means nothing.</summary>
    private static readonly HashSet<string> Unordered = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache-Control", "Pragma", "Vary", "Allow", "Access-Control-Allow-Methods", "Access-Control-Allow-Headers",
        "Access-Control-Expose-Headers",
    };

    /// <summary>
    /// True when both sides answered with the same redirect status: a browser follows <c>Location</c> (compared on its
    /// own) and never shows the body or reads its Content-Type (ADR 0131).
    /// </summary>
    public static bool SameRedirect(ResponseSnapshot legacy, ResponseSnapshot migrated) =>
        legacy.StatusCode == migrated.StatusCode && RedirectStatuses.Contains(legacy.StatusCode);

    public static IEnumerable<Diff> Compare(string exchangeId, ResponseSnapshot legacy, ResponseSnapshot migrated, SideNormalizers normalize)
    {
        var legacyHeaders = ByName(legacy.Headers);
        var migratedHeaders = ByName(migrated.Headers);
        var sides = new Sides(legacy, legacyHeaders, migrated, migratedHeaders);
        var names = legacyHeaders.Keys.Concat(migratedHeaders.Keys)
            .Where(n => !Ignored.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            var legacyValue = legacyHeaders.GetValueOrDefault(name);
            var migratedValue = migratedHeaders.GetValueOrDefault(name);

            if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var diff in CompareCookies(exchangeId, legacyValue, migratedValue))
                {
                    yield return diff;
                }

                continue;
            }

            if (string.Equals(legacyValue, migratedValue, StringComparison.Ordinal))
            {
                // The same text can still point at different targets: a migrated app that kept the legacy app's URL
                // (ADR 0033).
                if (legacyValue is not null
                    && !string.Equals(normalize.Legacy(legacyValue), normalize.Migrated(legacyValue), StringComparison.Ordinal))
                {
                    yield return new Diff(exchangeId, "header " + name, legacyValue, migratedValue, DiffClassification.Meaningful);
                }

                continue;
            }

            var classification = Classify(name, legacyValue, migratedValue, sides, normalize);
            if (classification is not null)
            {
                yield return new Diff(exchangeId, "header " + name, legacyValue, migratedValue, classification.Value);
            }
        }
    }

    private static HashSet<string> WithoutAcceptEncoding(string? vary)
    {
        var tokens = vary is null ? new HashSet<string>(StringComparer.Ordinal) : Tokens(vary);
        tokens.Remove("accept-encoding"); // Tokens lower-cases
        return tokens;
    }

    /// <summary>Null when the values mean the same; otherwise how much the difference matters.</summary>
    private static DiffClassification? Classify(string name, string? legacy, string? migrated, Sides sides, SideNormalizers normalize)
    {
        if (Harmless.Contains(name))
        {
            return DiffClassification.Harmless;
        }

        if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)
            && SameRedirect(sides.Legacy, sides.Migrated))
        {
            return DiffClassification.Harmless;
        }

        if (IsName(name, "Cache-Control")
            && (legacy is null || migrated is null || !Tokens(legacy).SetEquals(Tokens(migrated)))
            && CachedNoMoreWidely(sides))
        {
            return DiffClassification.Harmless;
        }

        // HTTP/1.1 caches ignore Pragma when Cache-Control is there; Cache-Control is compared on its own.
        if (IsName(name, "Pragma")
            && (legacy is null || sides.LegacyHeaders.ContainsKey("Cache-Control"))
            && (migrated is null || sides.MigratedHeaders.ContainsKey("Cache-Control")))
        {
            return DiffClassification.Harmless;
        }

        // Vary says which request headers select a stored response. No cache may store the migrated one.
        if (IsName(name, "Vary") && Cacheability.Of(sides.Migrated.StatusCode, sides.MigratedHeaders).Storage == Storage.None)
        {
            return DiffClassification.Harmless;
        }

        // Vary: Accept-Encoding comes from the host's compression (IIS, a proxy, a CDN), not the app (ADR 0191).
        if (IsName(name, "Vary") && WithoutAcceptEncoding(legacy).SetEquals(WithoutAcceptEncoding(migrated)))
        {
            return DiffClassification.Harmless;
        }

        if (legacy is null || migrated is null)
        {
            return DiffClassification.Meaningful;
        }

        if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
        {
            if (SameContentType(legacy, migrated))
            {
                return null;
            }

            return OnlyAsciiCharsetDiffers(legacy, sides.Legacy.Body, migrated, sides.Migrated.Body)
                ? DiffClassification.Harmless
                : DiffClassification.Meaningful;
        }

        if (string.Equals(name, "Location", StringComparison.OrdinalIgnoreCase))
        {
            // The two targets run on different hosts, so an absolute Location differs in its origin even when the
            // redirect is the same. Compare where it points within the app.
            return string.Equals(normalize.Legacy(LocalPart(legacy)), normalize.Migrated(LocalPart(migrated)), StringComparison.Ordinal)
                ? DiffClassification.Harmless
                : DiffClassification.Meaningful;
        }

        if (Unordered.Contains(name))
        {
            if (Tokens(legacy).SetEquals(Tokens(migrated)))
            {
                return null;
            }
        }
        else if (string.Equals(legacy.Trim(), migrated.Trim(), StringComparison.Ordinal))
        {
            return null;
        }

        return string.Equals(normalize.Legacy(legacy.Trim()), normalize.Migrated(migrated.Trim()), StringComparison.Ordinal)
            ? DiffClassification.Harmless
            : DiffClassification.Meaningful;
    }

    private static bool IsName(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the migrated response may be stored by no wider a set of caches than the legacy one (none, then only
    /// the browser's, then shared ones), and no cache may reuse it without asking the server first unless one could reuse
    /// the legacy response that way too (ADR 0131, ADR 0132). Fewer cache hits change speed, not what a user sees; a wider
    /// audience or a reuse without asking that legacy did not allow could.
    /// </summary>
    private static bool CachedNoMoreWidely(Sides sides)
    {
        var legacy = Cacheability.Of(sides.Legacy.StatusCode, sides.LegacyHeaders);
        var migrated = Cacheability.Of(sides.Migrated.StatusCode, sides.MigratedHeaders);
        return migrated.Storage <= legacy.Storage
            && (migrated.Reuse == Reuse.None || (migrated.Reuse == Reuse.Heuristic && legacy.Reuse != Reuse.None));
    }

    /// <summary>
    /// True when the two types differ only by one side naming an ASCII-compatible charset the other leaves out, and the
    /// body of the side without it is ASCII: any reader decodes it to the same text (ADR 0131).
    /// </summary>
    private static bool OnlyAsciiCharsetDiffers(string legacy, string? legacyBody, string migrated, string? migratedBody)
    {
        if (!MediaTypeHeaderValue.TryParse(legacy, out var a) || !MediaTypeHeaderValue.TryParse(migrated, out var b)
            || !string.Equals(a.MediaType, b.MediaType, StringComparison.OrdinalIgnoreCase)
            || (a.CharSet is null) == (b.CharSet is null))
        {
            return false;
        }

        var (named, bodyWithout) = a.CharSet is null ? (b, legacyBody) : (a, migratedBody);
        static HashSet<string> Others(MediaTypeHeaderValue value) =>
            value.Parameters.Where(p => !string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Name.ToLowerInvariant() + "=" + p.Value?.Trim('"').ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal);

        return AsciiCompatibleCharsets.Contains(named.CharSet!.Trim('"'))
            && Others(a).SetEquals(Others(b))
            && (bodyWithout ?? string.Empty).All(char.IsAscii);
    }

    private static Dictionary<string, string> ByName(IReadOnlyDictionary<string, string> headers)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers)
        {
            byName[name] = byName.TryGetValue(name, out var earlier) ? earlier + ", " + value : value;
        }

        return byName;
    }

    private static HashSet<string> Tokens(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

    // Media type and parameter names are case-insensitive, and so is the charset value. Parameter order means nothing.
    private static bool SameContentType(string legacy, string migrated)
    {
        if (!MediaTypeHeaderValue.TryParse(legacy, out var a) || !MediaTypeHeaderValue.TryParse(migrated, out var b))
        {
            return string.Equals(legacy.Trim(), migrated.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static HashSet<string> Parameters(MediaTypeHeaderValue value) =>
            value.Parameters.Select(p => p.Name.ToLowerInvariant() + "=" + p.Value?.Trim('"').ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal);

        return string.Equals(a.MediaType, b.MediaType, StringComparison.OrdinalIgnoreCase)
            && Parameters(a).SetEquals(Parameters(b));
    }

    private static string LocalPart(string location) =>
        Uri.TryCreate(location.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.PathAndQuery + uri.Fragment
            : location.Trim();

    /// <summary>
    /// Compares cookies by name, and each cookie by its attributes. Values are session ids and tokens, so they are not
    /// compared; nor are expiry dates, only whether the cookie has one. A cookie the other side does not set by the same
    /// name is paired with the other side's cookie of the same framework role, when each side has exactly one such
    /// cookie left (ADR 0058): <c>ASP.NET_SessionId</c> with <c>.AspNetCore.Session</c>. The rename alone is harmless;
    /// different attributes are meaningful.
    /// </summary>
    private static IEnumerable<Diff> CompareCookies(string exchangeId, string? legacy, string? migrated)
    {
        var legacyCookies = ParseCookies(legacy);
        var migratedCookies = ParseCookies(migrated);
        var pairs = RenamedPairs(
            legacyCookies.Keys.Where(n => !migratedCookies.ContainsKey(n)),
            migratedCookies.Keys.Where(n => !legacyCookies.ContainsKey(n)));
        var paired = pairs.Values.ToHashSet(StringComparer.Ordinal);

        foreach (var name in legacyCookies.Keys.Concat(migratedCookies.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (paired.Contains(name))
            {
                continue;
            }

            var a = legacyCookies.GetValueOrDefault(name);
            if (a is not null && pairs.TryGetValue(name, out var renamed))
            {
                var renamedAttributes = migratedCookies[renamed];
                yield return new Diff(
                    exchangeId, "header Set-Cookie " + name + " → " + renamed, Named(name, a), Named(renamed, renamedAttributes),
                    string.Equals(a, renamedAttributes, StringComparison.Ordinal) ? DiffClassification.Harmless : DiffClassification.Meaningful);
                continue;
            }

            var b = migratedCookies.GetValueOrDefault(name);
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                yield return new Diff(exchangeId, "header Set-Cookie " + name, a, b, DiffClassification.Meaningful);
            }
        }
    }

    private static string Named(string name, string attributes) => attributes.Length == 0 ? name : name + "; " + attributes;

    /// <summary>Legacy cookie name → the migrated cookie it was renamed to, one to one, by framework role only.</summary>
    private static Dictionary<string, string> RenamedPairs(IEnumerable<string> legacyOnly, IEnumerable<string> migratedOnly)
    {
        var legacyByRole = legacyOnly.Where(n => CookieRole(n) is not null).ToLookup(n => CookieRole(n)!);
        var migratedByRole = migratedOnly.Where(n => CookieRole(n) is not null).ToLookup(n => CookieRole(n)!);
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in legacyByRole)
        {
            var others = migratedByRole[group.Key].ToList();
            if (group.Count() == 1 && others.Count == 1)
            {
                pairs[group.Single()] = others[0];
            }
        }

        return pairs;
    }

    /// <summary>
    /// The role of a cookie that System.Web, OWIN or ASP.NET Core sets under its own default name, or null for any
    /// other cookie. Only these names are ever paired: an app's own cookies are compared by name.
    /// </summary>
    internal static string? CookieRole(string name) => name switch
    {
        "ASP.NET_SessionId" or ".AspNetCore.Session" => "session",
        ".ASPXAUTH" or ".AspNet.ApplicationCookie" or ".AspNetCore.Cookies" or ".AspNetCore.Identity.Application" => "sign-in",
        "__RequestVerificationToken" => "antiforgery",
        // MVC 5 appends a suffix for an app below the site root; ASP.NET Core one per app.
        _ when name.StartsWith("__RequestVerificationToken_", StringComparison.Ordinal)
            || name.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal) => "antiforgery",
        _ => null,
    };

    /// <summary>Cookie name → its attributes, sorted, in lower case.</summary>
    internal static Dictionary<string, string> ParseCookies(string? header)
    {
        var cookies = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(header))
        {
            return cookies;
        }

        // HttpClient joins several Set-Cookie headers with ", ". Expires dates contain a comma too, but never one
        // followed by "name=".
        foreach (var cookie in CookieSeparator().Split(header))
        {
            var parts = cookie.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var equals = parts[0].IndexOf('=', StringComparison.Ordinal);
            var name = (equals < 0 ? parts[0] : parts[0][..equals]).Trim();
            var attributes = parts.Skip(1)
                .Select(Attribute)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);
            cookies[name] = string.Join("; ", attributes);
        }

        return cookies;
    }

    private static string Attribute(string attribute)
    {
        var equals = attribute.IndexOf('=', StringComparison.Ordinal);
        var name = (equals < 0 ? attribute : attribute[..equals]).Trim().ToLowerInvariant();
        if (name is "expires" or "max-age")
        {
            return "persistent";
        }

        return equals < 0 ? name : name + "=" + attribute[(equals + 1)..].Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@",\s*(?=[^;,\s=]+=)")]
    private static partial Regex CookieSeparator();
}

/// <summary>Both responses of one exchange, with their headers by name.</summary>
internal sealed record Sides(
    ResponseSnapshot Legacy, Dictionary<string, string> LegacyHeaders, ResponseSnapshot Migrated, Dictionary<string, string> MigratedHeaders);

/// <summary>Which caches may store a response, widest last.</summary>
internal enum Storage
{
    None,
    Private,
    Shared,
}

/// <summary>When a cache may serve a stored response again without asking the server (RFC 9111 section 4.2).</summary>
internal enum Reuse
{
    /// <summary>Never: no-cache, a lifetime of 0, or an Expires that is already past.</summary>
    None,

    /// <summary>While the cache's own estimate says it is fresh: no lifetime is given (section 4.2.2).</summary>
    Heuristic,

    /// <summary>For the lifetime max-age, s-maxage or Expires gives.</summary>
    Explicit,
}

/// <summary>What RFC 9111 lets caches do with one response (ADR 0131).</summary>
/// <param name="Storage">Which caches may store it.</param>
/// <param name="Reuse">Whether a cache that stored it may serve it again without asking the server, and on what basis.</param>
internal sealed record Cacheability(Storage Storage, Reuse Reuse)
{
    public static Cacheability Of(int status, IReadOnlyDictionary<string, string> headers)
    {
        var directives = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (headers.TryGetValue("Cache-Control", out var cacheControl))
        {
            foreach (var directive in cacheControl.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var equals = directive.IndexOf('=', StringComparison.Ordinal);
                directives[equals < 0 ? directive : directive[..equals].Trim()] = equals < 0 ? null : directive[(equals + 1)..].Trim().Trim('"');
            }
        }
        else if (headers.TryGetValue("Pragma", out var pragma)
            && pragma.Split(',', StringSplitOptions.TrimEntries).Contains("no-cache", StringComparer.OrdinalIgnoreCase))
        {
            // Without Cache-Control, Pragma: no-cache means no-cache (RFC 9111 section 5.4).
            directives["no-cache"] = null;
        }

        var maxAge = Seconds(directives, "max-age");
        var sharedMaxAge = Seconds(directives, "s-maxage");
        var expires = headers.ContainsKey("Expires");
        var expiresLater = expires && ExpiresAfterDate(headers);

        // RFC 9111 section 3: a cache stores a response only with no-store absent and one of these present.
        var storable = !directives.ContainsKey("no-store")
            && (directives.ContainsKey("public") || directives.ContainsKey("private") || maxAge is not null
                || sharedMaxAge is not null || expires || HeuristicallyCacheable(status));
        if (!storable)
        {
            return new Cacheability(Storage.None, Reuse.None);
        }

        var storage = directives.ContainsKey("private") ? Storage.Private : Storage.Shared;

        // Explicit freshness wins over Expires, and an Expires that is not a later date is already stale
        // (RFC 9111 section 5.3), which also rules out heuristic freshness.
        var explicitLifetime = maxAge is not null || (storage == Storage.Shared && sharedMaxAge is not null);
        var reuse = explicitLifetime
            ? maxAge > 0 || (storage == Storage.Shared && sharedMaxAge > 0) ? Reuse.Explicit : Reuse.None
            : expires ? expiresLater ? Reuse.Explicit : Reuse.None
            : HeuristicallyCacheable(status) ? Reuse.Heuristic : Reuse.None;
        return new Cacheability(storage, directives.ContainsKey("no-cache") ? Reuse.None : reuse);
    }

    // Expires later than the response's Date, or than now when there is none. An invalid date such as "-1" is in the past.
    private static bool ExpiresAfterDate(IReadOnlyDictionary<string, string> headers)
    {
        if (!DateTimeOffset.TryParseExact(headers["Expires"], "r", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var expires))
        {
            return false;
        }

        var date = headers.TryGetValue("Date", out var value)
            && DateTimeOffset.TryParseExact(value, "r", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;
        return expires > date;
    }

    /// <summary>Statuses a cache may store without explicit freshness (RFC 9110 section 15.1).</summary>
    private static bool HeuristicallyCacheable(int status) =>
        status is 200 or 203 or 204 or 206 or 300 or 301 or 308 or 404 or 405 or 410 or 414 or 501;

    // A value that does not parse is treated as stale (RFC 9111 section 1.2.2).
    private static long? Seconds(Dictionary<string, string?> directives, string name) =>
        directives.TryGetValue(name, out var value)
            ? long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? seconds : 0
            : null;
}
