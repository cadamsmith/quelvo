using System.Text.Json;
using System.Text.Json.Serialization;
using Quelvo.Core;

namespace Quelvo.Evals;

public sealed record ExpectedOutcome(bool Builds, bool TestsPass, bool ReplayClean);

/// <summary>
/// One corpus app, pinned by commit SHA in the separate quelvo-corpus repo. <paramref name="Path"/> is the app's folder
/// inside that repo, with forward slashes (one repo folder can hold several apps); null means the repo root.
/// <paramref name="Support"/> lists files and folders outside it that its build needs, such as a <c>nuget.config</c> in a
/// parent folder and the local feed it names (ADR 0084): they are checked out at their repo paths, and codemods never
/// see them. <paramref name="Ported"/> lists internal packages the app consumes in a ported version (ADR 0102).
/// <paramref name="CommonShapes"/> marks the real apps whose errors set the bar for "Cover the common shapes" (ADR 0201).
/// </summary>
public sealed record CorpusEntry(
    string Name, string Repo, string Commit, IReadOnlyList<string> Shapes, ExpectedOutcome Expected, string? Path = null,
    IReadOnlyList<string>? Support = null, IReadOnlyList<PortedPackage>? Ported = null, bool CommonShapes = false);

/// <summary>
/// An internal package the entry's app consumes at <paramref name="Version"/>, ported from its source at
/// <paramref name="Path"/> (same repo and commit as the entry): the runner migrates <paramref name="Project"/> (relative to
/// that path), packs it into <paramref name="Feed"/> (a support folder), and migrates the app onto it (ADR 0102).
/// </summary>
public sealed record PortedPackage(string Id, string Version, string Path, string Project, string Feed);

public sealed record CorpusManifest(string? Description, IReadOnlyList<CorpusEntry> Entries)
{
    public static CorpusManifest Load(string path) =>
        JsonSerializer.Deserialize<CorpusManifest>(File.ReadAllText(path), EvalJson.Options)
        ?? throw new InvalidDataException($"Empty manifest: {path}");
}

/// <summary>Runs the agent on one corpus entry. The real implementation checks out the commit and migrates it.</summary>
public interface IEvalRunner
{
    Task<RunResult> RunAsync(CorpusEntry entry, CancellationToken cancellationToken = default);
}

public sealed record EvalScore(string Name, bool MetExpectations, RunResult Result);

public sealed record EvalRunSummary(int Total, int Passed, decimal TotalCostUsd, IReadOnlyList<EvalScore> Scores)
{
    /// <summary>A results file written by <see cref="EvalHarness.RunAsync"/>, e.g. a committed baseline.</summary>
    public static EvalRunSummary Load(string path) =>
        JsonSerializer.Deserialize<EvalRunSummary>(File.ReadAllText(path), EvalJson.Options)
        ?? throw new InvalidDataException($"Empty results file: {path}");
}

/// <summary>Load manifest → run each entry → score against expectations → write results JSON.</summary>
public sealed class EvalHarness(IEvalRunner runner)
{
    public async Task<EvalRunSummary> RunAsync(
        CorpusManifest manifest, string? resultsPath = null, CancellationToken cancellationToken = default)
    {
        var scores = new List<EvalScore>();
        foreach (var entry in manifest.Entries)
        {
            var result = await runner.RunAsync(entry, cancellationToken).ConfigureAwait(false);
            scores.Add(new EvalScore(entry.Name, Score(entry.Expected, result), result));
        }

        var summary = new EvalRunSummary(
            scores.Count, scores.Count(s => s.MetExpectations), scores.Sum(s => s.Result.CostUsd), scores);

        if (resultsPath is not null)
        {
            await File.WriteAllTextAsync(
                resultsPath, JsonSerializer.Serialize(summary, EvalJson.Options), cancellationToken).ConfigureAwait(false);
        }

        return summary;
    }

    /// <summary>A run meets expectations when it does at least as well as the known-good outcome.</summary>
    public static bool Score(ExpectedOutcome expected, RunResult actual) =>
        (!expected.Builds || actual.Built)
        && (!expected.TestsPass || actual.TestsPassed)
        && (!expected.ReplayClean || actual.ReplayClean);
}

internal static class EvalJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
