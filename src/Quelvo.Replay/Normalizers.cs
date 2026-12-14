using System.Globalization;
using System.Text.RegularExpressions;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>
/// ISO 8601 timestamps and legacy <c>/Date(ms)/</c> values, when they read as a moment of this replay run (ADR 0058):
/// from a few minutes before the run started until a minute after now. A value with an offset or <c>Z</c>, and a
/// <c>/Date(ms)/</c>, is one instant; a value without an offset counts when either its local or its UTC reading is in
/// the run, because a database <c>datetime</c> and a <c>DateTime</c> of unspecified kind carry no zone. A stored date,
/// or any date outside the run, stays a real difference.
/// </summary>
public sealed partial class TimestampNormalizer : INoiseNormalizer
{
    private readonly Func<DateTimeOffset> now;
    private readonly DateTimeOffset earliest;
    private readonly TimeSpan after;
    private readonly TimeZoneInfo zone;

    /// <summary>The run starts when the normalizer is created.</summary>
    public TimestampNormalizer()
        : this(() => DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeZoneInfo.Local)
    {
    }

    /// <param name="now">The clock; the run starts at its value when the normalizer is created.</param>
    /// <param name="before">How long before the run a value may be: app start-up, a session started before the first request.</param>
    /// <param name="after">How far ahead of the clock a value may be: another machine's clock running fast.</param>
    /// <param name="zone">The zone a value without an offset is read in, besides UTC.</param>
    public TimestampNormalizer(Func<DateTimeOffset> now, TimeSpan before, TimeSpan after, TimeZoneInfo zone)
        : this(now() - before, now, after, zone)
    {
    }

    private TimestampNormalizer(DateTimeOffset earliest, Func<DateTimeOffset> now, TimeSpan after, TimeZoneInfo zone)
    {
        this.now = now;
        this.earliest = earliest;
        this.after = after;
        this.zone = zone;
    }

    /// <summary>
    /// For a saved pass (ADR 0197): values read as moments of that pass, with the same margins as a live run. A value
    /// without an offset is read in UTC and at the offset the pass's machine had.
    /// </summary>
    public static TimestampNormalizer ForPass(DateTimeOffset startedAt, DateTimeOffset finishedAt) =>
        new(startedAt - TimeSpan.FromMinutes(5), () => finishedAt, TimeSpan.FromMinutes(1),
            TimeZoneInfo.CreateCustomTimeZone("pass", startedAt.Offset, "pass", "pass"));

    public string Name => "timestamp";

    public string Normalize(string content) => Pattern().Replace(content, match => InRun(match) ? "<timestamp>" : match.Value);

    private bool InRun(Match match)
    {
        if (match.Groups["ms"].Success)
        {
            return long.TryParse(match.Groups["ms"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ms)
                && ms is > -62_135_596_800_000 and < 253_402_300_800_000
                && InRun(DateTimeOffset.FromUnixTimeMilliseconds(ms), TimeSpan.Zero);
        }

        if (!DateTime.TryParseExact(
                match.Groups["local"].Value, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return false;
        }

        // A fraction keeps its instant; without one the value stands for its whole second.
        if (match.Groups["fraction"].Success)
        {
            var digits = match.Groups["fraction"].Value[1..];
            var ticks = long.Parse(digits.Length > 7 ? digits[..7] : digits.PadRight(7, '0'), CultureInfo.InvariantCulture);
            value = value.AddTicks(ticks);
        }

        var width = match.Groups["fraction"].Success ? TimeSpan.Zero : TimeSpan.FromSeconds(1);
        var offset = match.Groups["zone"].Value;
        if (offset.Length > 0)
        {
            var utcOffset = offset is "Z" or "z"
                ? TimeSpan.Zero
                : TimeSpan.ParseExact(offset[1..], @"hh\:mm", CultureInfo.InvariantCulture) * (offset[0] == '-' ? -1 : 1);
            return utcOffset.Duration() <= TimeSpan.FromHours(14) && InRun(new DateTimeOffset(value, utcOffset), width);
        }

        return InRun(new DateTimeOffset(value, TimeSpan.Zero), width)
            || (!zone.IsInvalidTime(value) && InRun(new DateTimeOffset(value, zone.GetUtcOffset(value)), width));
    }

    private bool InRun(DateTimeOffset value, TimeSpan width) => value + width >= earliest && value <= now() + after;

    [GeneratedRegex(@"(?<local>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?<fraction>\.\d+)?(?<zone>[Zz]|[+-]\d{2}:\d{2})?|\\?/Date\((?<ms>-?\d+)(?:[+-]\d{4})?\)\\?/")]
    private static partial Regex Pattern();
}

/// <summary>
/// GUIDs this run generated (ADR 0058). A GUID that appears anywhere in the recording, in a request or a response, is
/// data the app was given or already held, so it stays as it is and a change of it is a real difference. Only one the
/// recording has never seen, such as a new row's id or a correlation id, becomes <c>&lt;guid&gt;</c>.
/// </summary>
public sealed partial class GuidNormalizer : INoiseNormalizer
{
    private readonly HashSet<string> known;

    /// <summary>Every GUID is noise: for a run without a recording.</summary>
    public GuidNormalizer()
        : this([])
    {
    }

    /// <param name="known">GUIDs that are data, in any case; see <see cref="FoundIn"/>.</param>
    public GuidNormalizer(IEnumerable<string> known)
    {
        this.known = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
    }

    public string Name => "guid";

    public string Normalize(string content) => Pattern().Replace(content, match => known.Contains(match.Value) ? match.Value : "<guid>");

    /// <summary>Every GUID in a recording's requests and responses: paths, headers and bodies.</summary>
    public static IReadOnlySet<string> FoundIn(IEnumerable<RecordedExchange> recording)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exchange in recording)
        {
            IEnumerable<string?> texts =
            [
                exchange.Request.PathAndQuery, exchange.Request.Body, exchange.Response.Body,
                .. exchange.Request.Headers.Values, .. exchange.Response.Headers.Values,
            ];
            foreach (var text in texts)
            {
                if (text is null)
                {
                    continue;
                }

                foreach (Match match in Pattern().Matches(text))
                {
                    found.Add(match.Value);
                }
            }
        }

        return found;
    }

    // Not \b: a GUID after a letter or "_" ("repo_53d733f5-...", an element id) is still one; after or before more hex it is not.
    [GeneratedRegex(@"(?<![0-9a-fA-F])[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}(?![0-9a-fA-F])")]
    private static partial Regex Pattern();
}

/// <summary>
/// The value of the hidden antiforgery form field, <c>__RequestVerificationToken</c>, which MVC 5 and ASP.NET Core
/// both render: in any attribute order and with either quote (ADR 0058). The antiforgery cookie's value is never
/// compared, and its renamed name is paired by the header comparison.
/// </summary>
public sealed partial class AntiForgeryNormalizer : INoiseNormalizer
{
    public string Name => "antiforgery";

    public string Normalize(string content) => InputTag().Replace(
        content, tag => TokenName().IsMatch(tag.Value) ? Value().Replace(tag.Value, "${prefix}<antiforgery-token>${suffix}") : tag.Value);

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InputTag();

    [GeneratedRegex(@"\sname\s*=\s*(?:""__RequestVerificationToken""|'__RequestVerificationToken'|__RequestVerificationToken(?=[\s/>]))", RegexOptions.IgnoreCase)]
    private static partial Regex TokenName();

    [GeneratedRegex(@"(?<prefix>\svalue\s*=\s*(?<q>[""']))[^""']*(?<suffix>\k<q>)", RegexOptions.IgnoreCase)]
    private static partial Regex Value();
}

/// <summary>
/// The hidden inputs Web Forms renders for its own use: ViewState (split or not), event validation, the generator and
/// the postback fields (ADR 0193). Their values differ on every machine, and a rewrite has none of them, so they are
/// removed, with the <c>&lt;div class="aspNetHidden"&gt;</c> that held only them.
/// </summary>
public sealed partial class WebFormsStateNormalizer : INoiseNormalizer
{
    public string Name => "webforms-state";

    public string Normalize(string content)
    {
        if (content.IndexOf("__VIEWSTATE", StringComparison.Ordinal) < 0 && content.IndexOf("__EVENT", StringComparison.Ordinal) < 0)
        {
            return content;
        }

        var removed = InputTag().Replace(content, tag => StateName().IsMatch(tag.Value) && Hidden().IsMatch(tag.Value) ? "" : tag.Value);
        return EmptyHiddenDiv().Replace(removed, "");
    }

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InputTag();

    [GeneratedRegex(
        @"\sname\s*=\s*([""']?)(?:__VIEWSTATE[0-9]*|__VIEWSTATEFIELDCOUNT|__VIEWSTATEGENERATOR|__VIEWSTATEENCRYPTED|__EVENTVALIDATION|__EVENTTARGET|__EVENTARGUMENT|__LASTFOCUS|__PREVIOUSPAGE)\1(?=[\s/>])",
        RegexOptions.IgnoreCase)]
    private static partial Regex StateName();

    [GeneratedRegex(@"\stype\s*=\s*([""']?)hidden\1(?=[\s/>])", RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<div\s+class\s*=\s*([""'])aspNetHidden\1\s*>\s*</div>", RegexOptions.IgnoreCase)]
    private static partial Regex EmptyHiddenDiv();
}

/// <summary>
/// The version a bundler or static-file helper appends to an asset URL to bust caches: <c>/Content/css?v=D7-j98…</c>
/// from System.Web.Optimization, <c>/css/site.css?v=lknsbc…</c> from <c>asp-append-version</c>. It is a hash of the
/// file's contents, so it differs whenever the bytes differ, even when the page is the same. Long base64url values count
/// anywhere. Inside a <c>&lt;script&gt;</c> or <c>&lt;link&gt;</c> tag, values of 8 characters or more count too, such as
/// DragonBundles' 8 hex digits (ADR 0133). A short <c>v=2</c>, or a short value in an ordinary link, stays a real difference.
/// </summary>
public sealed partial class CacheBusterNormalizer : INoiseNormalizer
{
    public string Name => "cache-buster";

    public string Normalize(string content) =>
        AssetTag().Replace(Pattern().Replace(content, "<asset-version>"), tag => AssetTagVersion().Replace(tag.Value, "<asset-version>"));

    [GeneratedRegex(@"<(?:script|link)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex AssetTag();

    [GeneratedRegex(@"(?<=[?&](?:amp;)?v=)[A-Za-z0-9_-]{8,}(?:=|%3D){0,2}(?![A-Za-z0-9_-])")]
    private static partial Regex AssetTagVersion();

    [GeneratedRegex(@"(?<=[?&](?:amp;)?v=)[A-Za-z0-9_-]{16,}(?:=|%3D){0,2}(?![A-Za-z0-9_-])")]
    private static partial Regex Pattern();
}

/// <summary>
/// A date and time printed in a culture format, such as en-US <c>11/26/2026 7:11:11 PM</c> or <c>26/11/2026 19:11</c>:
/// the <c>DateTime.Now.ToString()</c> and <c>{0:g}</c> values legacy pages print (#66, ADR 0034). Only a date with a
/// time counts, and only when it reads as a moment of this replay run, from a few minutes before it started until a
/// minute after now, on the replaying machine's clock. A stored date, or any date outside the run, stays a real
/// difference.
/// </summary>
public sealed partial class LocalDateTimeNormalizer : INoiseNormalizer
{
    private readonly Func<DateTime> now;
    private readonly DateTime earliest;
    private readonly TimeSpan after;

    /// <summary>The run starts when the normalizer is created, on the local clock.</summary>
    public LocalDateTimeNormalizer()
        : this(() => DateTime.Now, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1))
    {
    }

    /// <param name="now">The local clock; the run starts at its value when the normalizer is created.</param>
    /// <param name="before">How long before the run a value may be: app start-up, a session started before the first request.</param>
    /// <param name="after">How far ahead of the clock a value may be: another machine's clock running fast.</param>
    public LocalDateTimeNormalizer(Func<DateTime> now, TimeSpan before, TimeSpan after)
        : this(now() - before, now, after)
    {
    }

    private LocalDateTimeNormalizer(DateTime earliest, Func<DateTime> now, TimeSpan after)
    {
        this.now = now;
        this.earliest = earliest;
        this.after = after;
    }

    /// <summary>
    /// For a saved pass (ADR 0197): values read as moments of that pass on its machine's wall clock, with the same
    /// margins as a live run.
    /// </summary>
    public static LocalDateTimeNormalizer ForPass(DateTimeOffset startedAt, DateTimeOffset finishedAt) =>
        new(startedAt.DateTime - TimeSpan.FromMinutes(5), () => finishedAt.DateTime, TimeSpan.FromMinutes(1));

    public string Name => "local-date-time";

    public string Normalize(string content) => Pattern().Replace(content, match => InRun(match) ? "<local-date-time>" : match.Value);

    private bool InRun(Match match)
    {
        var first = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture);
        var second = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
        var year = int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        var hasSeconds = match.Groups["second"].Success;
        var second0 = hasSeconds ? int.Parse(match.Groups["second"].Value, CultureInfo.InvariantCulture) : 0;

        if (match.Groups["ampm"].Success)
        {
            if (hour is < 1 or > 12)
            {
                return false;
            }

            var pm = char.ToUpperInvariant(match.Groups["ampm"].Value[0]) == 'P';
            hour = hour % 12 + (pm ? 12 : 0);
        }

        if (hour > 23 || minute > 59 || second0 > 59)
        {
            return false;
        }

        // Month first (en-US) or day first (en-GB, fr-FR and most others): whichever reads as a moment of the run.
        var latest = now() + after;
        foreach (var (month, day) in new[] { (first, second), (second, first) })
        {
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month) || year is < 1 or > 9999)
            {
                continue;
            }

            var value = new DateTime(year, month, day, hour, minute, second0, DateTimeKind.Local);
            // Without seconds the value stands for its whole minute.
            var end = hasSeconds ? value : value.AddSeconds(59);
            if (end >= earliest && value <= latest)
            {
                return true;
            }
        }

        return false;
    }

    // d/M/yyyy or M/d/yyyy, a space (or the narrow no-break space ICU puts before AM/PM), h:mm, optional :ss and AM/PM.
    [GeneratedRegex(@"(?<![\d/])(?<a>\d{1,2})/(?<b>\d{1,2})/(?<year>\d{4})[   ](?<hour>\d{1,2}):(?<minute>\d{2})(?::(?<second>\d{2}))?(?:[   ]?(?<ampm>[AaPp][Mm]))?(?![\d:A-Za-z])")]
    private static partial Regex Pattern();
}
