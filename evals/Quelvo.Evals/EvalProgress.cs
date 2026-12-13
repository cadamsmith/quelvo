using System.Text.Json;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>One entry in one eval run, as the site draws it (ADR 0223).</summary>
/// <param name="S">How far it got: an index into <see cref="EvalProgressFile.Stages"/>.</param>
/// <param name="E">Distinct errors the build reported.</param>
/// <param name="M">Whether it met the manifest's expectations.</param>
/// <param name="H">Errors in projects compiled behind a failed one (ADR 0199); null where they were not measured.</param>
public sealed record ProgressCell(int S, int E, bool M, int? H);

/// <param name="Date">When the run's results were written, UTC, ISO 8601.</param>
/// <param name="Commit">The quelvo commit that ran, or null where it is not public (the private archive's history).</param>
/// <param name="Source"><c>archive</c>, <c>baseline</c> or <c>nightly</c>.</param>
public sealed record ProgressPoint(string Date, string? Commit, string Source, IReadOnlyDictionary<string, ProgressCell> Cells);

/// <summary>The newest run added, kept even when it changed nothing and so added no point: it says the nightly ran.</summary>
public sealed record ProgressRun(string Date, string? Commit, string Source);

/// <param name="Kind"><c>real</c> or <c>synthetic</c> (invented for the corpus).</param>
public sealed record ProgressEntry(string Name, string Kind, IReadOnlyList<string> Shapes);

/// <summary>
/// The eval's progress for the site's /evals page (ADR 0223): the current manifest's entries and, oldest first, every run
/// measured on them. Only numbers: no build messages, paths or commit subjects. Cells of entries no longer in the
/// manifest are kept, so dropping or renaming an entry doesn't erase its history; the site draws only <see cref="Entries"/>.
/// </summary>
public sealed record EvalProgressFile(IReadOnlyList<string> Stages, IReadOnlyList<ProgressEntry> Entries, IReadOnlyList<ProgressPoint> Points,
    ProgressRun? LastRun = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public static EvalProgressFile? LoadOrNull(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<EvalProgressFile>(File.ReadAllText(path), Json) : null;

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

public static class EvalProgress
{
    public static ProgressCell Cell(EvalScore score) => new(
        (int)EvalComparison.Stage(score.Result),
        score.Result.BuildErrors.Count,
        score.MetExpectations,
        score.Result.Hidden?.Groups is { } hidden ? hidden.Sum(g => g.Count) : null);

    public static ProgressPoint Point(EvalRunSummary summary, DateTimeOffset date, string? commit, string source) => new(
        date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
        commit,
        source,
        summary.Scores.ToDictionary(s => s.Name, Cell, StringComparer.Ordinal));

    /// <summary>
    /// The history plus the new points, sorted by date. A point is kept only when it changes the manifest's entries:
    /// one with none of them, or the same cells for them as the point before, adds nothing to the chart. With
    /// <paramref name="current"/> false (an import), cells of other entries are left out too. <see cref="EvalProgressFile.LastRun"/>
    /// moves to the newest added run, kept or not.
    /// </summary>
    public static EvalProgressFile Merge(EvalProgressFile? history, CorpusManifest manifest, IReadOnlyList<ProgressPoint> added, bool keepOtherEntries = true)
    {
        var names = manifest.Entries.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, ProgressCell> Current(ProgressPoint point) =>
            point.Cells.Where(c => names.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);

        var points = new List<ProgressPoint>();
        foreach (var point in (history?.Points ?? []).Concat(added).OrderBy(p => p.Date, StringComparer.Ordinal))
        {
            var cells = Current(point);
            if (cells.Count == 0 || (points.Count > 0 && Same(Current(points[^1]), cells)))
            {
                continue;
            }

            points.Add(keepOtherEntries ? point : point with { Cells = cells });
        }

        var newest = added.OrderBy(p => p.Date, StringComparer.Ordinal).LastOrDefault();
        var lastRun = history?.LastRun;
        if (newest is not null && (lastRun is null || string.CompareOrdinal(newest.Date, lastRun.Date) > 0))
        {
            lastRun = new ProgressRun(newest.Date, newest.Commit, newest.Source);
        }

        var entries = manifest.Entries
            .Select(e => new ProgressEntry(e.Name, EvalDashboard.Kind(e.Name), e.Shapes))
            .OrderBy(e => e.Kind == "real" ? 0 : 1)
            .ToList();
        return new EvalProgressFile(EvalDashboard.StageNames, entries, points, lastRun);
    }

    private static bool Same(IReadOnlyDictionary<string, ProgressCell> a, IReadOnlyDictionary<string, ProgressCell> b) =>
        a.Count == b.Count && a.All(c => b.TryGetValue(c.Key, out var other) && other == c.Value);
}
