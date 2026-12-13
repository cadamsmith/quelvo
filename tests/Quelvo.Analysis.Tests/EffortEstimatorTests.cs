using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>The relative effort estimate (ADR 0141): weights, the count factor, the size term and the band scale.</summary>
public class EffortEstimatorTests
{
    private static ProjectInfo Project(string path, int? lines = null) =>
        new(Path.GetFileNameWithoutExtension(path), path, "C#", ProjectFormat.OldStyle, ["v4.7.2"], [])
        {
            Size = lines is { } l ? new ProjectSize(1, l, 0, 0, 0, 0) : null,
        };

    [Theory]
    [InlineData(Severity.High, 8)]
    [InlineData(Severity.Medium, 3)]
    [InlineData(Severity.Low, 1)]
    [InlineData(Severity.Info, 0)]
    public void Weighs_findings_by_severity(Severity severity, int weight) =>
        EffortEstimator.Weight(severity).ShouldBe(weight);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(139, 8)]
    public void Grows_with_the_count_on_a_log_scale(int count, int factor) =>
        EffortEstimator.CountFactor(count).ShouldBe(factor);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000, 2)]
    [InlineData(10_000, 7)]
    [InlineData(85_000, 13)]
    public void Size_points_grow_with_lines_on_a_log_scale(int lines, int points) =>
        EffortEstimator.SizePoints(new ProjectSize(1, lines, 0, 0, 0, 0)).ShouldBe(points);

    [Fact]
    public void A_project_without_a_size_gets_no_size_points() =>
        EffortEstimator.SizePoints(null).ShouldBe(0);

    [Theory]
    [InlineData(0, EffortBand.S)]
    [InlineData(29, EffortBand.S)]
    [InlineData(30, EffortBand.M)]
    [InlineData(59, EffortBand.M)]
    [InlineData(60, EffortBand.L)]
    [InlineData(159, EffortBand.L)]
    [InlineData(160, EffortBand.XL)]
    public void Bands_points_on_one_scale(int points, EffortBand band) =>
        EffortEstimator.Band(points).ShouldBe(band);

    [Fact]
    public void Sums_projects_largest_first_and_counts_findings_without_a_project()
    {
        var estimate = EffortEstimator.Estimate(
            [Project("Lib/Lib.csproj", lines: 1_000), Project("Web/Web.csproj"), Project("Vb/Vb.vbproj")],
            [
                new Finding("QV3003", Severity.High, "t", "m", "Web/Web.csproj", Count: 4),   // 8 × 3
                new Finding("QV2001", Severity.Medium, "t", "m", "Web/Web.csproj", Count: 1), // 3 × 1
                new Finding("QV0001", Severity.Info, "t", "m", "Lib/Lib.csproj"),            // 0
                new Finding("QV9999", Severity.Low, "t", "m"),                                // 1, no project
            ]);

        estimate.Projects.Select(p => (p.ProjectPath, p.FindingPoints, p.SizePoints, p.Points, p.Band)).ShouldBe(
        [
            ("Web/Web.csproj", 27, 0, 27, EffortBand.S),
            ("Lib/Lib.csproj", 0, 2, 2, EffortBand.S),
            ("Vb/Vb.vbproj", 0, 0, 0, EffortBand.S),
        ]);
        estimate.Points.ShouldBe(30);
        estimate.Band.ShouldBe(EffortBand.M);
        estimate.Note.ShouldContain("not hours");
        estimate.Note.ShouldContain("not a price tier");
    }

    [Fact]
    public void Every_scan_carries_an_estimate()
    {
        var result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("LegacyShop"));
        result.Effort.ShouldNotBeNull();
        result.Effort.Projects.Count.ShouldBe(result.Inventory.Projects.Count);
        result.Effort.Points.ShouldBe(result.Effort.Projects.Sum(p => p.Points));
    }
}
