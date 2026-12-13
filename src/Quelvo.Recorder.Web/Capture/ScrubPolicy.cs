// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay (net10.0) for the side-effect
// stubs (ADR 0053), so it must not use System.Web and must build for both.
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Recorder.Web;

/// <summary>
/// What the scrubber keeps and redacts (ADR 0023): per-app allow-lists, the built-in name rules, PII patterns, whether
/// response bodies are kept, and the key for session and user keys. Built from appSettings by <see cref="FromSettings"/>.
/// </summary>
public sealed class ScrubPolicy
{
    public const string KeepHeadersSetting = "Quelvo.Recorder:KeepHeaders";
    public const string KeepFieldsSetting = "Quelvo.Recorder:KeepFields";
    public const string ResponseBodiesSetting = "Quelvo.Recorder:ResponseBodies";
    public const string HashKeySetting = "Quelvo.Recorder:HashKey";
    public const string PiiPatternSettingPrefix = "Quelvo.Recorder:PiiPattern:";

    /// <summary>The shortest <see cref="HashKeySetting"/> accepted, in characters.</summary>
    public const int MinHashKeyLength = 16;

    /// <summary>
    /// How long one PII pattern may run on one value or body before it is treated as unscrubbable (ADR 0024).
    /// </summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Headers never kept, whatever the allow-list says (ADR 0010).</summary>
    public static readonly HashSet<string> AlwaysRedactedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie",
    };

    public static readonly HashSet<string> BuiltInRequestHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Accept", "Accept-Charset", "Accept-Encoding", "Accept-Language", "Cache-Control", "Content-Encoding",
        "Content-Length", "Content-Type", "Host", "If-Match", "If-Modified-Since", "If-None-Match",
        "If-Unmodified-Since", "Pragma", "Range", "X-HTTP-Method-Override", "X-Requested-With",
    };

    public static readonly HashSet<string> BuiltInResponseHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Cache-Control", "Content-Encoding", "Content-Length", "Content-Type", "ETag", "Expires", "Last-Modified",
        "Pragma", "Vary",
    };

    /// <summary>Web Forms fields that name controls and pages, not data. Matched on the whole name.</summary>
    public static readonly HashSet<string> BuiltInFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "__EVENTTARGET", "__EVENTARGUMENT", "__LASTFOCUS", "__VIEWSTATEGENERATOR",
    };

    // Name rules for secrets: a long word anywhere in the last segment, a short word only as the whole segment,
    // because inside longer names short words hit ordinary fields ("ssn" is in "BusinessName").
    private static readonly string[] SecretWordsAnywhere = { "password", "passwd", "secret", "token", "apikey", "credential" };

    private static readonly HashSet<string> SecretWordsWhole = new HashSet<string>(StringComparer.Ordinal)
    {
        "pwd", "pin", "ssn", "cvv", "cvc", "cardnumber",
    };

    private readonly HashSet<string> keepHeaders;
    private readonly HashSet<string> keepFields;
    private readonly byte[] hashKey;

    public ScrubPolicy(
        IEnumerable<string>? keepHeaders = null,
        IEnumerable<string>? keepFields = null,
        IEnumerable<PiiPattern>? customPatterns = null,
        bool keepResponseBodies = true,
        byte[]? hashKey = null)
    {
        this.keepHeaders = new HashSet<string>(keepHeaders ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        this.keepFields = new HashSet<string>(keepFields ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var patterns = new List<PiiPattern>(PiiPattern.BuiltIn);
        patterns.AddRange(customPatterns ?? Array.Empty<PiiPattern>());
        Patterns = patterns;
        KeepResponseBodies = keepResponseBodies;
        this.hashKey = hashKey ?? RandomKey();
    }

    /// <summary>The policy with no app settings: built-in rules, response bodies kept, a random hash key.</summary>
    public static ScrubPolicy Default() => new ScrubPolicy();

    public IReadOnlyList<PiiPattern> Patterns { get; }

    public bool KeepResponseBodies { get; }

    /// <summary>
    /// Builds a policy from appSettings. Throws <see cref="ArgumentException"/> for a setting that cannot be applied,
    /// so the caller can switch recording off rather than scrub less than intended.
    /// </summary>
    public static ScrubPolicy FromSettings(IEnumerable<KeyValuePair<string, string?>> settings)
    {
        IEnumerable<string>? keepHeaders = null;
        IEnumerable<string>? keepFields = null;
        var keepResponseBodies = true;
        byte[]? hashKey = null;
        var patterns = new List<PiiPattern>();

        foreach (var setting in settings)
        {
            var key = setting.Key ?? string.Empty;
            var value = setting.Value ?? string.Empty;
            if (key.Equals(KeepHeadersSetting, StringComparison.OrdinalIgnoreCase))
            {
                keepHeaders = SplitList(value);
            }
            else if (key.Equals(KeepFieldsSetting, StringComparison.OrdinalIgnoreCase))
            {
                keepFields = SplitList(value);
            }
            else if (key.Equals(ResponseBodiesSetting, StringComparison.OrdinalIgnoreCase))
            {
                var mode = value.Trim();
                if (mode.Equals("omit", StringComparison.OrdinalIgnoreCase))
                {
                    keepResponseBodies = false;
                }
                else if (!mode.Equals("keep", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"{ResponseBodiesSetting} must be \"keep\" or \"omit\", not \"{mode}\".");
                }
            }
            else if (key.Equals(HashKeySetting, StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length < MinHashKeyLength)
                {
                    throw new ArgumentException($"{HashKeySetting} must be at least {MinHashKeyLength} characters.");
                }

                hashKey = Encoding.UTF8.GetBytes(value);
            }
            else if (key.StartsWith(PiiPatternSettingPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var name = key.Substring(PiiPatternSettingPrefix.Length).Trim();
                if (name.Length == 0)
                {
                    throw new ArgumentException($"{key}: a PII pattern needs a name after the prefix.");
                }

                try
                {
                    patterns.Add(new PiiPattern(name, new Regex(value, RegexOptions.CultureInvariant, PatternTimeout)));
                }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException($"{key}: not a valid regular expression: {ex.Message}", ex);
                }
            }
        }

        return new ScrubPolicy(keepHeaders, keepFields, patterns, keepResponseBodies, hashKey);
    }

    public bool KeepsRequestHeader(string name) =>
        !AlwaysRedactedHeaders.Contains(name) && (BuiltInRequestHeaders.Contains(name) || keepHeaders.Contains(name));

    public bool KeepsResponseHeader(string name) =>
        !AlwaysRedactedHeaders.Contains(name) && (BuiltInResponseHeaders.Contains(name) || keepHeaders.Contains(name));

    /// <summary>
    /// True when a query, form or JSON value under this name is kept: the name is built in or allow-listed (whole name
    /// or last segment), and it does not look like a secret.
    /// </summary>
    public bool KeepsField(string name)
    {
        if (IsSecretName(name))
        {
            return false;
        }

        return BuiltInFields.Contains(name) || keepFields.Contains(name) || keepFields.Contains(LastSegment(name));
    }

    /// <summary>
    /// The always-redacted name rule. The last segment, without <c>_</c> and <c>-</c> and ignoring case, contains a
    /// long secret word or is a short one.
    /// </summary>
    public static bool IsSecretName(string name)
    {
        var segment = LastSegment(name).Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
        if (SecretWordsWhole.Contains(segment))
        {
            return true;
        }

        foreach (var word in SecretWordsAnywhere)
        {
            if (segment.IndexOf(word, StringComparison.Ordinal) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The part of a field name after the last <c>$</c>, <c>.</c> or <c>]</c>, after dropping trailing indexes:
    /// <c>ctl00$Main$Quantity</c>, <c>Items[0].Quantity</c> and <c>Quantity[2]</c> all give <c>Quantity</c>.
    /// </summary>
    public static string LastSegment(string name)
    {
        var end = name.Length;
        while (end > 0 && name[end - 1] == ']')
        {
            var open = name.LastIndexOf('[', end - 1);
            if (open < 0)
            {
                break;
            }

            end = open;
        }

        if (end == 0)
        {
            return string.Empty;
        }

        var start = name.LastIndexOfAny(new[] { '$', '.', ']' }, end - 1) + 1;
        return start >= end ? name.Substring(0, end) : name.Substring(start, end - start);
    }

    /// <summary>Keyed HMAC-SHA256 of a session id or user name, as lowercase hex. Never the raw value.</summary>
    public string Hash(string value)
    {
        using (var hmac = new HMACSHA256(hashKey))
        {
            var bytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(value));
            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    private static List<string> SplitList(string value)
    {
        var list = new List<string>();
        foreach (var item in value.Split(','))
        {
            var trimmed = item.Trim();
            if (trimmed.Length > 0)
            {
                list.Add(trimmed);
            }
        }

        return list;
    }

    private static byte[] RandomKey()
    {
        var key = new byte[32];
        using (var random = RandomNumberGenerator.Create())
        {
            random.GetBytes(key);
        }

        return key;
    }
}
