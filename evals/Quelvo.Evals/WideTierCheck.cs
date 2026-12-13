using System.Text.Json;
using Quelvo.Analysis;
using Quelvo.Codemods;

namespace Quelvo.Evals;

public sealed record ScanSummary(int Projects, int Findings, IReadOnlyDictionary<string, int> FindingsByRule, string? Error);

/// <summary>
/// The wide-tier result for one app (issue #49). <see cref="Alone"/> runs each codemod on the original tree;
/// <see cref="Chained"/> runs them in pipeline order, each on the previous one's output, so codemods that only accept
/// SDK-style projects get input too.
/// </summary>
public sealed record WideTierReport(
    string App,
    int Files,
    int ProjectFiles,
    ScanSummary Scan,
    IReadOnlyList<StepResult> Alone,
    IReadOnlyList<StepResult> Chained)
{
    public IReadOnlyList<CheckFailure> Failures =>
        [.. Alone.SelectMany(s => s.Failures), .. Chained.SelectMany(s => s.Failures)];

    /// <summary>Codemods pass when none threw and none was non-idempotent. Scan findings are reported, never scored.</summary>
    public bool Passed => Failures.Count == 0 && Scan.Error is null;

    public string ToJson() => JsonSerializer.Serialize(this, EvalJson.Options);
}

/// <summary>
/// The deterministic wide-tier check from issue #49: <c>quelvo scan</c>, then every codemod's idempotency, on an app
/// that is never built or run. Reads the tree once and works in memory, so the imported app is never modified.
/// </summary>
public sealed class WideTierCheck(IReadOnlyList<CodemodStep> pipeline)
{
    /// <summary>Every codemod, in the order a migration would run them: the same pipeline <c>quelvo migrate</c> runs.</summary>
    public static IReadOnlyList<CodemodStep> DefaultPipeline => CodemodPipeline.Default;

    public static WideTierCheck CreateDefault() => new(DefaultPipeline);

    public WideTierReport Run(string rootPath)
    {
        var tree = LoadTree(rootPath);
        var alone = pipeline.Select(step => RunStep(tree, step).Result).ToList();

        var chained = new List<StepResult>();
        var current = tree;
        foreach (var step in pipeline)
        {
            (current, var result) = RunStep(current, step);
            chained.Add(result);
        }

        return new WideTierReport(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath))),
            tree.Count,
            tree.Keys.Count(CodemodPipeline.IsProjectFile),
            Scan(rootPath),
            alone,
            chained);
    }

    /// <summary>Every file under <paramref name="rootPath"/>, as <see cref="SourceTree.Load"/> reads it; a binary file maps to an empty string.</summary>
    public static SortedDictionary<string, string> LoadTree(string rootPath) => SourceTree.Load(rootPath).Texts;

    /// <summary>Runs one codemod over every file or project in <paramref name="tree"/> and checks each result is a fixed point.</summary>
    public static (SortedDictionary<string, string> Tree, StepResult Result) RunStep(
        IReadOnlyDictionary<string, string> tree, CodemodStep step)
    {
        var run = CodemodPipeline.RunStep(tree, step);
        return (run.Tree, run.Result);
    }

    private static ScanSummary Scan(string rootPath)
    {
        try
        {
            var result = ScanPipeline.CreateDefault().Run(rootPath);
            var byRule = result.Findings
                .GroupBy(f => f.RuleId, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(f => f.Count), StringComparer.Ordinal);
            return new ScanSummary(result.Inventory.Projects.Count, result.Findings.Count, byRule, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ScanSummary(0, 0, new Dictionary<string, int>(), $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
