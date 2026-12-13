using System.Text.Json;
using System.Text.RegularExpressions;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>
/// Renders the eval's history as one self-contained HTML page (ADR 0168): how far each entry gets, per version of the
/// baseline, with error counts, error codes and shared failures. The page loads nothing: its style, its data and the
/// script that draws its charts are all inline, as in the confidence report (ADR 0068).
/// </summary>
public static partial class EvalDashboard
{
    /// <summary>The stages, in order, as <see cref="EvalComparison.Stage"/> ranks them.</summary>
    internal static readonly string[] StageNames = ["setup", "restore", "compile", "clean build", "tests pass"];

    private const int TopCodes = 6;

    public static string Render(IReadOnlyList<EvalSnapshot> snapshots, CorpusManifest? manifest, DateTimeOffset generated)
    {
        var data = Data(snapshots, manifest, generated);
        var json = JsonSerializer.Serialize(data, JsonOptions);
        return Template.Replace("/*DATA*/null", json, StringComparison.Ordinal);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record VersionData(string? Commit, string Date, string Subject, IReadOnlyList<string> Adrs, bool Working);

    /// <param name="Current">In the latest version. An entry taken out of the eval still counts in older versions' totals, as
    /// measured then, but gets no row, card or log line (UC Davis left for its toolkit's licence, ADR 0205).</param>
    private sealed record EntryData(string Name, string Kind, IReadOnlyList<string> Shapes, bool? ExpectBuilds, bool? ExpectTests, bool? ExpectReplay,
        bool Current);

    /// <summary>One entry in one version: stage, distinct errors, met, built, tests, and its most frequent error codes.</summary>
    /// <param name="H">Errors behind failed projects (ADR 0199), not shown by the build; null where they were not measured.</param>
    private sealed record CellData(int S, int E, bool M, bool B, bool T, int? X, IReadOnlyDictionary<string, int> C, int? H);

    private sealed record CodeData(string Code, int Count, IReadOnlyList<string> Entries);

    private sealed record GroupData(string Code, string Message, IReadOnlyList<string> Entries, int Occurrences);

    private sealed record DetailData(string? Failure, IReadOnlyList<string> NotRun, IReadOnlyList<string> Messages);

    private sealed record Payload(
        string Generated,
        IReadOnlyList<string> Stages,
        IReadOnlyList<VersionData> Versions,
        IReadOnlyList<EntryData> Entries,
        IReadOnlyDictionary<string, IReadOnlyList<CellData?>> Cells,
        IReadOnlyList<CodeData> Codes,
        IReadOnlyList<GroupData> Groups,
        IReadOnlyDictionary<string, DetailData> Details);

    private static Payload Data(IReadOnlyList<EvalSnapshot> snapshots, CorpusManifest? manifest, DateTimeOffset generated)
    {
        var versions = snapshots.Select(s => new VersionData(
            s.Commit?[..Math.Min(7, s.Commit.Length)],
            s.Date.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            s.Subject,
            [.. AdrNumber().Matches(s.Subject).SelectMany(m => m.Groups["n"].Captures.Select(c => c.Value)).Distinct()],
            s.Commit is null)).ToList();

        // Entries in the latest version's order, then any that only older versions had.
        var names = snapshots.Count == 0 ? [] : snapshots[^1].Summary.Scores.Select(s => s.Name)
            .Concat(snapshots.SelectMany(s => s.Summary.Scores.Select(x => x.Name)))
            .Distinct(StringComparer.Ordinal).ToList();
        var byName = manifest?.Entries.ToDictionary(e => e.Name, StringComparer.Ordinal) ?? [];
        var current = snapshots.Count == 0 ? [] : snapshots[^1].Summary.Scores.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var entries = names
            .Select(n => byName.TryGetValue(n, out var e)
                ? new EntryData(n, Kind(n), e.Shapes, e.Expected.Builds, e.Expected.TestsPass, e.Expected.ReplayClean, current.Contains(n))
                : new EntryData(n, Kind(n), [], null, null, null, current.Contains(n)))
            .OrderBy(e => e.Kind == "real" ? 0 : 1)
            .ToList();

        var cells = entries.ToDictionary(
            e => e.Name,
            e => (IReadOnlyList<CellData?>)[.. snapshots.Select(s => s.Summary.Scores.FirstOrDefault(x => x.Name == e.Name) is { } score ? Cell(score) : null)],
            StringComparer.Ordinal);

        var latest = snapshots.Count == 0 ? null : snapshots[^1].Summary;
        var codes = latest is null ? [] : latest.Scores
            .SelectMany(s => s.Result.BuildErrors.Select(e => (s.Name, e.Code)))
            .GroupBy(x => x.Code)
            .Select(g => new CodeData(g.Key, g.Count(), [.. g.Select(x => x.Name).Distinct().Order(StringComparer.Ordinal)]))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
        var groups = latest is null ? [] : EvalComparison.Groups(latest)
            .Where(g => g.Entries.Count > 1).Take(12)
            .Select(g => new GroupData(g.Code, g.Message, g.Entries, g.Occurrences))
            .ToList();
        var details = latest is null ? new Dictionary<string, DetailData>() : latest.Scores.ToDictionary(
            s => s.Name,
            s => new DetailData(s.Result.FailureReason, s.Result.NotRun,
                [.. s.Result.BuildErrors.GroupBy(e => (e.Code, e.Message)).OrderByDescending(g => g.Count()).Take(8)
                    .Select(g => $"{g.Key.Code} ×{g.Count()}: {g.Key.Message}")]),
            StringComparer.Ordinal);

        return new Payload(
            generated.ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture),
            StageNames, versions, entries, cells, codes, groups, details);
    }

    private static CellData Cell(EvalScore score)
    {
        var result = score.Result;
        var codes = result.BuildErrors.GroupBy(e => e.Code)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(TopCodes)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return new CellData((int)EvalComparison.Stage(result), result.BuildErrors.Count, score.MetExpectations, result.Built, result.TestsPassed,
            result.Tests?.Executed, codes,
            // Early ADR 0199 baselines recorded a hidden compile without its groups: not measured, as far as this chart goes.
            result.Hidden?.Groups is { } hidden ? hidden.Sum(g => g.Count) : null);
    }

    /// <summary>Synthetic apps are the ones this repo invented (their names say so); the rest are real apps.</summary>
    internal static string Kind(string name) => name.StartsWith("synthetic-", StringComparison.Ordinal) ? "synthetic" : "real";

    [GeneratedRegex(@"ADRs?\s+(?<n>\d{4})(?:(?:,\s*|\s+and\s+)(?<n>\d{4}))*")]
    private static partial Regex AdrNumber();
}
