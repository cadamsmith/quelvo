using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>How far a run got: each stage hides the errors of the ones after it (ADR 0082).</summary>
public enum RunStage
{
    /// <summary>The entry could not be checked out or set up; nothing was built.</summary>
    Setup,

    /// <summary>NuGet restore failed (an <c>NU</c> error): no compile errors are known.</summary>
    Restore,

    /// <summary>Restored, did not compile.</summary>
    Compile,

    /// <summary>Built clean, tests did not run or did not all pass.</summary>
    Built,

    /// <summary>Built clean, and at least one test ran and none failed (ADR 0147).</summary>
    TestsPassed,
}

public enum EntryChange
{
    Same,
    Better,
    Regressed,
    New,
    Missing,
}

/// <summary>A build error without its line, which codemods shift: the key for comparing two runs.</summary>
public sealed record ErrorKey(string Code, string? File, string Message)
{
    public static ErrorKey Of(BuildError error) => new(error.Code, error.File, error.Message);

    public override string ToString() => $"{Code} {File}: {Message}";
}

/// <summary>One entry compared with the baseline: what changed, why it counts as a regression, and the error delta.</summary>
public sealed record EntryComparison(
    string Name,
    EntryChange Change,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<ErrorKey> NewErrors,
    IReadOnlyList<ErrorKey> GoneErrors);

/// <summary>A build error (code and exact message) and the entries that hit it, for failure grouping.</summary>
public sealed record FailureGroup(string Code, string Message, IReadOnlyList<string> Entries, int Occurrences);

/// <summary>
/// Regression detection between runs and failure grouping across entries (ADR 0082). A regression is a step back
/// in how far an entry gets, never a change in its error count: error counts are lower bounds, and fixing one layer
/// (a using, a restore) shows the errors it hid.
/// </summary>
public static class EvalComparison
{
    public static RunStage Stage(RunResult result) =>
        result.NotRun.Contains("build") ? RunStage.Setup
        : result.Built && result.TestsPassed ? RunStage.TestsPassed
        : result.Built ? RunStage.Built
        : result.BuildErrors.Any(e => e.Code.StartsWith("NU", StringComparison.Ordinal)) ? RunStage.Restore
        : RunStage.Compile;

    public static IReadOnlyList<EntryComparison> Compare(EvalRunSummary baseline, EvalRunSummary current)
    {
        var before = baseline.Scores.ToDictionary(s => s.Name, s => s.Result, StringComparer.Ordinal);
        var comparisons = new List<EntryComparison>();
        foreach (var score in current.Scores)
        {
            if (!before.Remove(score.Name, out var old))
            {
                comparisons.Add(new EntryComparison(score.Name, EntryChange.New, [], [], []));
                continue;
            }

            comparisons.Add(Compare(score.Name, old, score.Result));
        }

        comparisons.AddRange(before.Keys.Order(StringComparer.Ordinal)
            .Select(name => new EntryComparison(name, EntryChange.Missing, ["in the baseline, not in this run"], [], [])));
        return comparisons;
    }

    private static EntryComparison Compare(string name, RunResult old, RunResult now)
    {
        var reasons = new List<string>();
        var (oldStage, newStage) = (Stage(old), Stage(now));
        if (newStage < oldStage)
        {
            reasons.Add($"got to {Describe(newStage)}, was {Describe(oldStage)}");
        }

        if (now.CodemodFailures > old.CodemodFailures)
        {
            reasons.Add($"{now.CodemodFailures} codemod failure(s), was {old.CodemodFailures}");
        }

        // Only against tests that ran before: an entry whose tests run for the first time has reached a later stage, and
        // its failures are the new baseline (ADR 0147).
        if ((old.Tests?.Executed ?? 0) > 0 && (now.Tests?.Failed ?? 0) > (old.Tests?.Failed ?? 0))
        {
            reasons.Add($"{now.Tests!.Failed} failed test(s), was {old.Tests?.Failed ?? 0}");
        }

        if ((old.Tests?.Executed ?? 0) > 0 && (now.Tests?.Executed ?? 0) == 0 && newStage >= RunStage.Built)
        {
            reasons.Add($"no tests ran, {old.Tests!.Executed} did before");
        }

        if (now.UnwrittenFiles > old.UnwrittenFiles)
        {
            reasons.Add($"{now.UnwrittenFiles} file(s) not written, was {old.UnwrittenFiles}");
        }

        var oldErrors = old.BuildErrors.Select(ErrorKey.Of).ToHashSet();
        var newErrors = now.BuildErrors.Select(ErrorKey.Of).ToHashSet();
        IReadOnlyList<ErrorKey> added = [.. newErrors.Except(oldErrors).Order(KeyOrder.Instance)];
        IReadOnlyList<ErrorKey> gone = [.. oldErrors.Except(newErrors).Order(KeyOrder.Instance)];
        var change = reasons.Count > 0 ? EntryChange.Regressed
            : newStage > oldStage || (newStage == oldStage && added.Count == 0 && gone.Count > 0) ? EntryChange.Better
            : EntryChange.Same;
        return new EntryComparison(name, change, reasons, added, gone);
    }

    private static string Describe(RunStage stage) => stage switch
    {
        RunStage.Setup => "setup",
        RunStage.Restore => "restore",
        RunStage.Compile => "compile",
        RunStage.Built => "a clean build",
        RunStage.TestsPassed => "passing tests",
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    /// <summary>
    /// Build errors with the same code and message across entries, most entries first. With
    /// <paramref name="includeHidden"/>, the errors behind failed projects count too (ADR 0199).
    /// </summary>
    public static IReadOnlyList<FailureGroup> Groups(EvalRunSummary summary, bool includeHidden = false) =>
        [.. summary.Scores
            .SelectMany(s => s.Result.BuildErrors.Select(e => (s.Name, e.Code, e.Message, Count: 1))
                .Concat(includeHidden ? (s.Result.Hidden?.Groups ?? []).Select(g => (s.Name, g.Code, g.Message, g.Count)) : []))
            .GroupBy(x => (x.Code, x.Message))
            .Select(g => new FailureGroup(g.Key.Code, g.Key.Message, [.. g.Select(x => x.Name).Distinct().Order(StringComparer.Ordinal)], g.Sum(x => x.Count)))
            .OrderByDescending(g => g.Entries.Count).ThenByDescending(g => g.Occurrences)
            .ThenBy(g => g.Code, StringComparer.Ordinal).ThenBy(g => g.Message, StringComparer.Ordinal)];

    private sealed class KeyOrder : IComparer<ErrorKey>
    {
        public static KeyOrder Instance { get; } = new();

        public int Compare(ErrorKey? x, ErrorKey? y) =>
            string.CompareOrdinal(x?.ToString(), y?.ToString());
    }
}
