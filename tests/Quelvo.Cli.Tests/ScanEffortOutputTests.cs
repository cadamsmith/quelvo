using Quelvo.Core;

namespace Quelvo.Cli.Tests;

/// <summary>How the effort estimate (ADR 0141) is written, and that older scan files still load.</summary>
public class ScanEffortOutputTests
{
    [Fact]
    public void A_scan_file_without_an_estimate_still_loads()
    {
        var result = ScanOutput.ReadJson("""{ "inventory": { "rootPath": "x", "solutions": [], "projects": [] }, "findings": [] }""");
        result.Effort.ShouldBeNull();
    }

    [Fact]
    public void The_estimate_round_trips_through_json_with_its_note()
    {
        var effort = new EffortEstimate(42, EffortBand.M, [new ProjectEffort("Web/Web.csproj", 40, 2, 42, EffortBand.M)]);
        using var output = new StringWriter();
        ScanOutput.WriteJson(new ScanResult(new Inventory("x", [], []), []) { Effort = effort }, output);

        output.ToString().ShouldContain("\"band\": \"M\"");
        output.ToString().ShouldContain("not a price tier");
        ScanOutput.ReadJson(output.ToString()).Effort!.Projects.Single().Points.ShouldBe(42);
    }

    [Fact]
    public void The_text_output_says_what_the_band_is_not()
    {
        var effort = new EffortEstimate(42, EffortBand.M, [new ProjectEffort("Web/Web.csproj", 40, 2, 42, EffortBand.M)]);
        using var output = new StringWriter();
        ScanOutput.WriteTables(new ScanResult(new Inventory("x", [], []), []) { Effort = effort }, output);

        output.ToString().ShouldContain("EFFORT  M (42 points). Relative size against Quelvo's reference apps, uncalibrated: not hours, not days, not a price tier.");
        output.ToString().ShouldContain("Web/Web.csproj  M     42      40        2");
    }
}
