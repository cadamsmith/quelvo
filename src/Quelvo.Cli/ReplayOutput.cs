using System.Text.Json;
using System.Text.Json.Serialization;
using Quelvo.Replay;

namespace Quelvo.Cli;

/// <summary>Prints a replay result for a reader, and writes the whole result as JSON for tools.</summary>
public static class ReplayOutput
{
    /// <summary>How much of each side of a diff the text output shows; the JSON file has everything.</summary>
    public const int MaxValueLength = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteJsonFile(ReplayResult result, string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, ToJson(result));
    }

    /// <summary>
    /// Reads back a result written by <see cref="WriteJsonFile"/>, for <c>quelvo report</c>. The counts in the file are
    /// not read: <see cref="ReplayResult"/> computes them again from the lists.
    /// </summary>
    public static ReplayResult ReadJsonFile(string path) => FromJson(File.ReadAllText(path));

    public static ReplayResult FromJson(string json) =>
        JsonSerializer.Deserialize<ReplayResult>(json, JsonOptions)
        ?? throw new JsonException("The replay result file holds no result.");

    public static string ToJson(ReplayResult result) => JsonSerializer.Serialize(
        new
        {
            result.Clean,
            result.RequestsReplayed,
            RequestsSkipped = result.Skipped.Count,
            result.RequestsWithRedactedInput,
            result.RequestsWithRefreshedInput,
            result.RequestsWithErrors,
            result.DatabaseCompared,
            result.SignInsFailed,
            result.SideEffectsCompared,
            result.SideEffectsUnmatched,
            result.FilesCompared,
            MeaningfulDiffs = result.Diffs.Count(d => d.Classification == DiffClassification.Meaningful),
            AcceptedDiffs = result.Diffs.Count(d => d.Classification == DiffClassification.Accepted),
            HarmlessDiffs = result.Diffs.Count(d => d.Classification == DiffClassification.Harmless),
            result.Diffs,
            result.Skipped,
            result.SignIns,
            result.SideEffects,
            result.FilesWritten,
            result.Exchanges,
        },
        JsonOptions);

    /// <summary>How many files each target wrote or removed, for the text output and the reports.</summary>
    public static string FileCounts(ReplayResult result)
    {
        var perTarget = result.FilesWritten
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .Select(g => $"{g.Key} {g.Count()}");
        return result.FilesWritten.Count == 0
            ? "compared at the end of each pass; neither app wrote or removed a file"
            : $"compared at the end of each pass; files written or removed: {string.Join(", ", perTarget)}";
    }

    /// <param name="acceptRules">The accept file's rules and how many diffs each accepted (ADR 0035); empty without one.</param>
    public static void WriteText(ReplayResult result, TextWriter output, IReadOnlyList<AcceptRuleUse>? acceptRules = null)
    {
        acceptRules ??= [];
        var meaningful = result.Diffs.Where(d => d.Classification == DiffClassification.Meaningful).ToList();
        var accepted = result.Diffs.Count(d => d.Classification == DiffClassification.Accepted);
        var harmless = result.Diffs.Count(d => d.Classification == DiffClassification.Harmless);
        var exchanges = result.Exchanges.ToDictionary(e => e.ExchangeId, StringComparer.Ordinal);

        output.WriteLine(
            $"Requests replayed: {result.RequestsReplayed}   skipped: {result.Skipped.Count}   " +
            $"with redacted input: {result.RequestsWithRedactedInput}   with fresh tokens: {result.RequestsWithRefreshedInput}   " +
            $"without a response: {result.RequestsWithErrors}");
        output.WriteLine(result.DatabaseCompared
            ? "Database side effects: compared at the end of each pass"
            : "Database side effects: NOT compared (no databases given)");
        output.WriteLine(result.SideEffectsCompared
            ? $"Stubbed side effects: {SideEffectCounts(result)}"
            : "Stubbed side effects: NOT compared (no --stubs): outbound HTTP calls and mail were not checked");
        output.WriteLine(result.FilesCompared
            ? $"Files on disk: {FileCounts(result)}"
            : "Files on disk: NOT compared (no --legacy-files/--migrated-files)");
        if (result.SignIns.Count > 0)
        {
            var perTarget = result.SignIns
                .GroupBy(s => s.Target, StringComparer.Ordinal)
                .Select(g => $"{g.Key} {g.Count(s => s.Succeeded)} of {g.Count()}");
            output.WriteLine($"Sign-ins succeeded: {string.Join(", ", perTarget)}");
        }

        output.WriteLine(acceptRules.Count > 0 || accepted > 0
            ? $"Differences: {meaningful.Count} meaningful, {accepted} accepted, {harmless} harmless"
            : $"Differences: {meaningful.Count} meaningful, {harmless} harmless");

        var withDiffs = meaningful.Select(d => d.ExchangeId).ToHashSet(StringComparer.Ordinal);
        var identical = result.Exchanges.Count(e => !withDiffs.Contains(e.ExchangeId));
        output.WriteLine($"Requests with no meaningful difference: {identical} of {result.RequestsReplayed}");

        if (result.SignInsFailed > 0)
        {
            output.WriteLine();
            output.WriteLine("FAILED SIGN-INS (everything after one is compared signed out)");
            foreach (var signIn in result.SignIns.Where(s => !s.Succeeded))
            {
                var how = signIn.Recorded ? "recorded login" : "before";
                output.WriteLine($"  {signIn.Target} as {signIn.UserName}, {how} [{signIn.ExchangeId}]: {signIn.Error}");
            }
        }

        if (result.SideEffectsUnmatched > 0)
        {
            output.WriteLine();
            output.WriteLine("UNANSWERED STUB CALLS (no route in the stubs file; the app got a 404)");
            foreach (var call in result.SideEffects.Where(c => c.Unmatched))
            {
                var where = call.ExchangeId is null ? "outside any request" : $"[{call.ExchangeId}]";
                output.WriteLine($"  {call.Target ?? "between passes"} {where}: {call.Stub} {call.Description}");
            }
        }

        if (meaningful.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("MEANINGFUL DIFFERENCES");
            foreach (var group in meaningful.GroupBy(d => d.ExchangeId, StringComparer.Ordinal))
            {
                output.WriteLine(exchanges.TryGetValue(group.Key, out var exchange)
                    ? $"  {exchange.Method} {exchange.PathAndQuery}  [{group.Key}]{Redacted(exchange)}"
                    : $"  {group.Key}");
                if (exchange is not null)
                {
                    foreach (var (side, snapshot) in new[] { ("legacy", exchange.Legacy), ("migrated", exchange.Migrated) })
                    {
                        if (snapshot.Error is not null)
                        {
                            output.WriteLine($"    {side} gave no response: {snapshot.Error}");
                        }
                    }
                }

                if (BodyRegions(group) is { } regions)
                {
                    output.WriteLine(regions);
                }

                foreach (var diff in group)
                {
                    output.WriteLine($"    {diff.Field}");
                    if (diff.Field.StartsWith("side-effect ", StringComparison.Ordinal) && diff.Legacy is not null && diff.Migrated is not null)
                    {
                        WriteSideEffectLines(diff, output);
                        continue;
                    }

                    output.WriteLine($"      legacy:   {Shorten(diff.Legacy)}");
                    output.WriteLine($"      migrated: {Shorten(diff.Migrated)}");
                }
            }
        }

        if (acceptRules.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("ACCEPTED (by the accept file)");
            foreach (var use in acceptRules)
            {
                var rule = use.Rule;
                var where = rule.Path is null ? "" : $" on {rule.Path}";
                output.WriteLine(use.Accepted == 0
                    ? $"  unused  {rule.Field}{where}: matched nothing in this run"
                    : $"  {use.Accepted,6}  {rule.Field}{where}: {rule.Reason}");
            }
        }

        if (result.Skipped.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("SKIPPED (not sent)");
            foreach (var skipped in result.Skipped)
            {
                output.WriteLine($"  {skipped.Method} {skipped.PathAndQuery}  [{skipped.ExchangeId}]: {skipped.Reason}");
            }
        }

        output.WriteLine();
        output.WriteLine(result.Clean ? "Result: CLEAN" : "Result: NOT CLEAN");
    }

    /// <summary>
    /// How many regions of a text body differ (ADR 0032), so a reader sees at once whether a page differs in one place
    /// or all over. Null when the body is not text or does not differ.
    /// </summary>
    private static string? BodyRegions(IGrouping<string, Diff> diffs)
    {
        var listed = diffs.Count(d => d.Field.StartsWith("body line ", StringComparison.Ordinal));
        if (listed == 0)
        {
            return null;
        }

        var more = diffs.Any(d => d.Field == "body (more)");
        return $"    body: {listed} differing {(listed == 1 ? "region" : "regions")}{(more ? " listed, and more" : "")}";
    }

    /// <summary>
    /// A stub call both apps made with different content: the call's first line, then only the lines one side has and
    /// the other does not, so a changed line at the end of a long mail is not cut off.
    /// </summary>
    private static void WriteSideEffectLines(Diff diff, TextWriter output)
    {
        var legacy = diff.Legacy!.Split('\n');
        var migrated = diff.Migrated!.Split('\n');
        output.WriteLine($"      call:     {Shorten(legacy[0])}");
        foreach (var line in legacy.Skip(1).Except(migrated.Skip(1), StringComparer.Ordinal))
        {
            output.WriteLine($"      legacy:   {Shorten(line)}");
        }

        foreach (var line in migrated.Skip(1).Except(legacy.Skip(1), StringComparer.Ordinal))
        {
            output.WriteLine($"      migrated: {Shorten(line)}");
        }
    }

    private static string SideEffectCounts(ReplayResult result)
    {
        var perTarget = result.SideEffects
            .GroupBy(c => c.Target ?? "between passes", StringComparer.Ordinal)
            .Select(g => $"{g.Key} {g.Count()} ({g.Count(c => c.Compared)} compared)");
        var counts = result.SideEffects.Count == 0 ? "no calls" : string.Join(", ", perTarget);
        return result.SideEffectsUnmatched == 0 ? counts : $"{counts}; {result.SideEffectsUnmatched} unanswered";
    }

    private static string Redacted(ReplayedExchange exchange) =>
        exchange.Redacted.Count == 0 ? "" : $"  (sent with redacted {string.Join(", ", exchange.Redacted)})";

    private static string Shorten(string? value)
    {
        if (value is null)
        {
            return "(none)";
        }

        var oneLine = value.ReplaceLineEndings(" ");
        return oneLine.Length <= MaxValueLength ? oneLine : string.Concat(oneLine.AsSpan(0, MaxValueLength), "…");
    }
}
