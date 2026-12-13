namespace Quelvo.Analysis;

/// <summary>Orders findings so the worst blockers come first. Runs last in the pipeline.</summary>
public sealed class BlockerRanker : IAnalyzer
{
    public string Name => "blocker-ranker";

    public void Analyze(AnalysisContext context)
    {
        var ranked = context.Findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.ProjectPath, StringComparer.Ordinal)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ToList();

        context.Findings.Clear();
        context.Findings.AddRange(ranked);
    }
}
