using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// UNC path literals (ADR 0142): <c>\\server\share</c> in regular, verbatim and interpolated strings. Device paths,
/// escapes, local paths and URLs get no finding, and no finding names a server or share.
/// </summary>
public class UncPathsScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("UncPaths"));

    [Fact]
    public void Counts_unc_literals_in_every_string_form()
    {
        var finding = Result.Findings.ShouldHaveSingleItem();
        finding.RuleId.ShouldBe("QV2025");
        finding.Severity.ShouldBe(Severity.Medium);
        finding.ProjectPath.ShouldBe("Reports.Web/Reports.Web.csproj");
        finding.Count.ShouldBe(4); // the constant, the regular string, the interpolated string, the Path.Combine argument
        finding.Location.ShouldBe("Reports.Web/Exports/ShareFolders.cs:9");
    }

    [Fact]
    public void Names_no_server_or_share()
    {
        var finding = Result.Findings.Single();
        foreach (var name in new[] { "fileserver", "archive01", "nas-02", "reports", "backups" })
        {
            finding.Message.ShouldNotContain(name);
        }
    }
}
