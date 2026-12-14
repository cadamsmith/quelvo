using System.Globalization;
using System.Net.Http.Headers;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>
/// Compares responses and database state (ADR 0028). Status codes, headers and bodies are compared; JSON bodies by
/// structure, other text bodies as normalized text with one diff per differing region (ADR 0032). A difference that
/// disappears once the noise normalizers have run is harmless; anything left is meaningful. A JSON array with the same
/// items in another order is one meaningful diff, and a framework cookie that was only renamed is harmless (ADR 0058).
/// Responses are normalized per side first: each target's own origin becomes <c>&lt;target&gt;</c> (ADR 0033).
/// </summary>
public sealed class NormalizingDiffEngine(IReadOnlyList<INoiseNormalizer> normalizers) : IDiffEngine
{
    /// <summary>
    /// How many diffs one body or one table may report (JSON paths, text regions or rows); the rest are summed up in
    /// one more diff.
    /// </summary>
    public int MaxDiffsPerItem { get; init; } = 50;

    private SideNormalizers? sides;

    /// <summary>The legacy target's base URL: its origin is noise in the legacy side's responses (ADR 0033).</summary>
    public Uri? LegacyOrigin { get; init; }

    /// <summary>The migrated target's base URL: its origin is noise in the migrated side's responses (ADR 0033).</summary>
    public Uri? MigratedOrigin { get; init; }

    /// <summary>
    /// The normalizers for the legacy side, when they differ from the shared ones: a saved pass's timestamps read as
    /// moments of that pass, not of this run (ADR 0197). Null uses the shared normalizers on both sides.
    /// </summary>
    public IReadOnlyList<INoiseNormalizer>? LegacyNormalizers { get; init; }

    /// <summary>
    /// The default normalizers. Create it when the run starts: the timestamp normalizers take the run's start from the
    /// clock (ADR 0034, ADR 0058).
    /// </summary>
    /// <param name="recording">
    /// The recording being replayed: a GUID found in it is data, not noise (ADR 0058). Without it every GUID is noise.
    /// </param>
    /// <param name="savedLegacy">
    /// A saved pass that stands for the legacy side (ADR 0197): its timestamps are noise when they read as moments of
    /// that pass. Its target's base URL is the legacy origin.
    /// </param>
    public static NormalizingDiffEngine CreateDefault(
        Uri? legacyOrigin = null, Uri? migratedOrigin = null, IEnumerable<RecordedExchange>? recording = null,
        ReplayPass? savedLegacy = null)
    {
        var exchanges = recording?.ToList() ?? [];
        return new(Defaults(exchanges, new TimestampNormalizer(), new LocalDateTimeNormalizer()))
        {
            LegacyOrigin = savedLegacy?.Target.BaseAddress ?? legacyOrigin,
            MigratedOrigin = migratedOrigin,
            LegacyNormalizers = savedLegacy is null
                ? null
                : Defaults(
                    exchanges,
                    TimestampNormalizer.ForPass(savedLegacy.StartedAt, savedLegacy.FinishedAt),
                    LocalDateTimeNormalizer.ForPass(savedLegacy.StartedAt, savedLegacy.FinishedAt)),
        };
    }

    private static List<INoiseNormalizer> Defaults(
        IReadOnlyList<RecordedExchange> recording, TimestampNormalizer timestamps, LocalDateTimeNormalizer localDateTimes) =>
        [
            new AspNetErrorPageNormalizer(),
            timestamps, localDateTimes,
            new GuidNormalizer(GuidNormalizer.FoundIn(recording)), new AntiForgeryNormalizer(),
            // The Web Forms page rules find a Web Forms page by its __VIEWSTATE input, so they run before it is removed.
            new WebFormsPlumbingNormalizer(), WebFormsControlIdNormalizer.FromRecording(recording),
            new WebFormsStateNormalizer(), new BrowserEquivalentHtmlNormalizer(),
            new CacheBusterNormalizer(),
        ];

    public IReadOnlyList<Diff> Compare(string exchangeId, ResponseSnapshot legacy, ResponseSnapshot migrated)
    {
        var diffs = new List<Diff>();

        if (legacy.StatusCode != migrated.StatusCode)
        {
            diffs.Add(new Diff(
                exchangeId, "status", legacy.StatusCode.ToString(CultureInfo.InvariantCulture),
                migrated.StatusCode.ToString(CultureInfo.InvariantCulture), DiffClassification.Meaningful));
        }

        // A request that got no response has no headers or body to compare; the status diff and the error say it all.
        if (legacy.Error is not null || migrated.Error is not null)
        {
            return diffs;
        }

        var normalize = Sides();
        diffs.AddRange(HeaderComparer.Compare(exchangeId, legacy, migrated, normalize));
        var bodies = new List<Diff>();
        CompareBodies(exchangeId, "body", legacy, migrated, normalize, bodies);

        // A browser follows a redirect and never shows its body (ADR 0131). Files have no status, so this is not in
        // CompareBodies.
        diffs.AddRange(HeaderComparer.SameRedirect(legacy, migrated)
            ? bodies.Select(d => d with { Classification = DiffClassification.Harmless })
            : bodies);
        return diffs;
    }

    public IReadOnlyList<Diff> CompareDatabases(DatabaseState legacy, DatabaseState migrated) =>
        DatabaseStateComparer.Compare(legacy, migrated, new SideNormalizers(NormalizeLegacy, Normalize), MaxDiffsPerItem);

    public IReadOnlyList<Diff> CompareSideEffects(
        string exchangeId, IReadOnlyList<SideEffectCall> legacy, IReadOnlyList<SideEffectCall> migrated) =>
        SideEffectComparer.Compare(exchangeId, legacy, migrated, Sides(), MaxDiffsPerItem);

    public IReadOnlyList<Diff> CompareFiles(IReadOnlyList<FolderChanges> legacy, IReadOnlyList<FolderChanges> migrated) =>
        FileChangeComparer.Compare(legacy, migrated, Sides(), CompareBodies);

    /// <param name="field">The diff field: <c>body</c> for a response, <c>file &lt;path&gt;</c> for a written file.</param>
    private void CompareBodies(
        string exchangeId, string field, ResponseSnapshot legacy, ResponseSnapshot migrated, SideNormalizers normalize, List<Diff> diffs)
    {
        // A non-text body has no text to compare. A different hash is still a difference, never "equal" (#96).
        if (legacy.BinaryHash is not null || migrated.BinaryHash is not null)
        {
            // Both sides are documents replay can read: compare what a reader sees, not the bytes (ADR 0070). Same text
            // still has to point at the same target on both sides, as for text bodies (ADR 0033).
            if (legacy.ContentText is { } legacyText && migrated.ContentText is { } migratedText)
            {
                var sameText = string.Equals(legacyText, migratedText, StringComparison.Ordinal)
                    && string.Equals(normalize.Legacy(legacyText), normalize.Migrated(legacyText), StringComparison.Ordinal);
                if (sameText && legacy.BinaryHash == migrated.BinaryHash)
                {
                    return;
                }

                diffs.AddRange(sameText
                    ? [new Diff(exchangeId, field, DescribeContentEqual(legacy), DescribeContentEqual(migrated), DiffClassification.Harmless)]
                    : TextBodyComparer.Compare(exchangeId, legacyText, migratedText, normalize, ignoreWhitespace: false, MaxDiffsPerItem, field));
                return;
            }

            if (legacy.BinaryHash == migrated.BinaryHash)
            {
                return;
            }

            diffs.Add(new Diff(
                exchangeId, field, DescribeBinary(legacy), DescribeBinary(migrated), DiffClassification.Meaningful));
            return;
        }

        // The same text can still point at different targets: a migrated app that kept the legacy app's URL (ADR 0033).
        if (string.Equals(legacy.Body, migrated.Body, StringComparison.Ordinal)
            && (legacy.Body is null || string.Equals(normalize.Legacy(legacy.Body), normalize.Migrated(legacy.Body), StringComparison.Ordinal)))
        {
            return;
        }

        if (legacy.Body is null || migrated.Body is null)
        {
            diffs.Add(new Diff(
                exchangeId, field, TextBodyComparer.Excerpt(legacy.Body), TextBodyComparer.Excerpt(migrated.Body),
                DiffClassification.Meaningful));
            return;
        }

        var legacyType = MediaType(legacy.Headers);
        var migratedType = MediaType(migrated.Headers);

        // A body sent with no type (replay sniffed it as text) is read as the other side's markup when it starts like
        // markup: System.Web sends a page so after the app clears the response (Bonobo's error pages).
        legacyType ??= Untyped(legacy.Body, migratedType);
        migratedType ??= Untyped(migrated.Body, legacyType);

        if (IsJson(legacyType, legacy.Body) && IsJson(migratedType, migrated.Body))
        {
            var sink = new DiffSink(exchangeId, field, MaxDiffsPerItem);
            if (JsonBodyComparer.TryCompare(legacy.Body, migrated.Body, normalize, sink))
            {
                diffs.AddRange(sink.Finish());
                return;
            }
        }

        // A script that differs only in its layout: the same code (ADR 0189).
        if (IsScript(legacyType) && IsScript(migratedType) && ScriptBodies.SameCode(normalize.Legacy(legacy.Body), normalize.Migrated(migrated.Body)))
        {
            var (rawLegacy, rawMigrated) = TextBodyComparer.Excerpts(legacy.Body, migrated.Body);
            diffs.Add(new Diff(exchangeId, field, rawLegacy, rawMigrated, DiffClassification.Harmless));
            return;
        }

        var ignoreWhitespace = IsMarkup(legacyType) && IsMarkup(migratedType);
        diffs.AddRange(TextBodyComparer.Compare(
            exchangeId, legacy.Body, migrated.Body, normalize, ignoreWhitespace, MaxDiffsPerItem, field));
    }

    private static string? DescribeBinary(ResponseSnapshot response) =>
        response.BinaryHash is null
            ? TextBodyComparer.Excerpt(response.Body)
            : $"binary body differs: {response.BinaryLength.ToString(CultureInfo.InvariantCulture)} bytes, sha256 {response.BinaryHash[..12]}";

    private static string DescribeContentEqual(ResponseSnapshot response) =>
        $"bytes differ, content equal: {response.BinaryLength.ToString(CultureInfo.InvariantCulture)} bytes, sha256 {response.BinaryHash![..12]}";

    private string Normalize(string content) => Apply(normalizers, content);

    private string NormalizeLegacy(string content) => Apply(LegacyNormalizers ?? normalizers, content);

    private static string Apply(IReadOnlyList<INoiseNormalizer> list, string content) =>
        list.Aggregate(content, (current, normalizer) => normalizer.Normalize(current));

    // Each side's own origin goes first, so the shared normalizers see "<target>/items/1/pic" on both sides.
    private SideNormalizers Sides() =>
        sides ??= new SideNormalizers(Side(LegacyOrigin, NormalizeLegacy), Side(MigratedOrigin, Normalize));

    private static Func<string, string> Side(Uri? baseAddress, Func<string, string> normalize)
    {
        var origin = TargetOrigin.For(baseAddress);
        return origin is null ? normalize : (string content) => normalize(origin.Rewrite(content));
    }

    private static string? MediaType(IReadOnlyDictionary<string, string> headers)
    {
        foreach (var (name, value) in headers)
        {
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                return MediaTypeHeaderValue.TryParse(value, out var parsed) ? parsed.MediaType?.ToLowerInvariant() : null;
            }
        }

        return null;
    }

    // A declared JSON type, or no useful type and a body that looks like a JSON object or array. MVC 5 sometimes sends
    // JSON as text/html or text/plain, so a body that parses is compared as JSON when either side says "text" too.
    private static bool IsJson(string? mediaType, string body)
    {
        if (mediaType is not null && (mediaType == "application/json" || mediaType.EndsWith("+json", StringComparison.Ordinal)))
        {
            return true;
        }

        var start = body.TrimStart();
        return (mediaType is null || mediaType.StartsWith("text/", StringComparison.Ordinal))
            && (start.StartsWith('{') || start.StartsWith('['));
    }

    private static bool IsScript(string? mediaType) =>
        mediaType is "text/javascript" or "application/javascript" or "application/x-javascript" or "text/ecmascript" or "application/ecmascript";

    private static string? Untyped(string body, string? otherType) =>
        IsMarkup(otherType) && body.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal) ? otherType : null;

    private static bool IsMarkup(string? mediaType) =>
        mediaType is "text/html" or "application/xhtml+xml" or "text/xml" or "application/xml"
        || (mediaType?.EndsWith("+xml", StringComparison.Ordinal) ?? false);
}

/// <summary>How each side's content is normalized before the two are compared: the same noise, each side's own origin.</summary>
internal readonly record struct SideNormalizers(Func<string, string> Legacy, Func<string, string> Migrated);

/// <summary>Collects the diffs of one body or table, up to a limit, and sums up the rest in one more diff.</summary>
internal sealed class DiffSink(string exchangeId, string fieldPrefix, int max)
{
    private readonly List<Diff> diffs = [];
    private int omitted;
    private bool omittedMeaningful;

    /// <summary>Stops long walks once the limit is far behind: the summary then says "at least".</summary>
    public bool Full => diffs.Count + omitted >= max * 20;

    public void Add(string field, string? legacy, string? migrated, DiffClassification classification)
    {
        if (diffs.Count < max)
        {
            diffs.Add(new Diff(exchangeId, fieldPrefix + field, legacy, migrated, classification));
            return;
        }

        omitted++;
        omittedMeaningful |= classification == DiffClassification.Meaningful;
    }

    public IReadOnlyList<Diff> Finish()
    {
        if (omitted > 0)
        {
            var count = (Full ? "at least " : string.Empty) + omitted.ToString(CultureInfo.InvariantCulture);
            diffs.Add(new Diff(
                exchangeId, fieldPrefix + " (more)", $"{count} more differences not listed", null,
                omittedMeaningful ? DiffClassification.Meaningful : DiffClassification.Harmless));
        }

        return diffs;
    }
}
