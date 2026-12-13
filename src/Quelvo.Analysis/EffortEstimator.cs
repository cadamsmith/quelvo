using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// A rough, relative effort estimate from a scan (ADR 0141). Every weight and threshold here is an assumption whose only
/// evidence is the corpus; they are recalibrated from logged engagement hours once those exist. Pure: no I/O.
/// </summary>
public static class EffortEstimator
{
    /// <summary>Points per finding before the count factor: High 8, Medium 3, Low 1, Info 0.</summary>
    public static int Weight(Severity severity) => severity switch
    {
        Severity.High => 8,
        Severity.Medium => 3,
        Severity.Low => 1,
        _ => 0,
    };

    /// <summary>1 + floor(log2(count)): one use is 1, two or three are 2, four to seven are 3, 139 is 8.</summary>
    public static int CountFactor(int count) => 1 + (int)Math.Floor(Math.Log2(Math.Max(count, 1)));

    /// <summary>round(2 × log2(1 + lines / 1,000)): 1,000 lines is 2, 10,000 is 7, 85,000 is 13. Null size is 0.</summary>
    public static int SizePoints(ProjectSize? size) =>
        size is null ? 0 : (int)Math.Round(2 * Math.Log2(1 + (size.SourceLines / 1000.0)), MidpointRounding.AwayFromZero);

    /// <summary>
    /// One scale for a project and for a whole scan: below 30 is S, below 60 M, below 160 L, otherwise XL. Set so the
    /// corpus apps spread out (ADR 0141): the already-migrated eShop copies are S, NuGet Gallery is XL.
    /// </summary>
    public static EffortBand Band(int points) =>
        points >= 160 ? EffortBand.XL : points >= 60 ? EffortBand.L : points >= 30 ? EffortBand.M : EffortBand.S;

    public static EffortEstimate Estimate(IReadOnlyList<ProjectInfo> projects, IReadOnlyList<Finding> findings)
    {
        var perProject = projects
            .Select(project =>
            {
                var findingPoints = findings
                    .Where(f => f.ProjectPath == project.Path)
                    .Sum(f => Weight(f.Severity) * CountFactor(f.Count));
                var sizePoints = SizePoints(project.Size);
                var points = findingPoints + sizePoints;
                return new ProjectEffort(project.Path, findingPoints, sizePoints, points, Band(points));
            })
            .OrderByDescending(p => p.Points)
            .ThenBy(p => p.ProjectPath, StringComparer.Ordinal)
            .ToList();

        // Findings not tied to a project (none today) still count toward the whole.
        var unassigned = findings
            .Where(f => f.ProjectPath is null || projects.All(p => p.Path != f.ProjectPath))
            .Sum(f => Weight(f.Severity) * CountFactor(f.Count));
        var total = perProject.Sum(p => p.Points) + unassigned;
        return new EffortEstimate(total, Band(total), perProject);
    }
}
