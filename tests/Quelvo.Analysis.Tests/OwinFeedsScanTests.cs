using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Rules found missing by the wide-tier check on NuGet Gallery (#51): OWIN, Web API OData, and Web API referenced through
/// its WebHost package instead of the meta-package. Plus the ActionLink call with a controller name in third place (#32).
/// </summary>
public class OwinFeedsScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("OwinFeeds"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV1011", Severity.High),   // Web API OData
            ("QV1001", Severity.Medium), // MVC 5
            ("QV1005", Severity.Medium), // Web API 2, through WebHost
            ("QV1010", Severity.Medium), // OWIN
            ("QV2010", Severity.Medium), // ActionLink with a null third argument
            ("QV2011", Severity.Medium), // ActionLink with a controller name third, four arguments
        ]);
    }

    [Fact]
    public void Owin_is_one_finding_however_many_owin_packages_match()
    {
        Single("QV1010").Location.ShouldBe("Microsoft.Owin.Host.SystemWeb 4.2.2");
        Single("QV1010").Message.ShouldContain("middleware");
    }

    [Fact]
    public void OData_is_high_because_the_feeds_are_rewritten()
    {
        Single("QV1011").Location.ShouldBe("Microsoft.AspNet.WebApi.OData 5.7.0");
        Single("QV1011").Message.ShouldContain("different package with its own routing");
    }

    [Fact]
    public void Web_api_is_flagged_without_the_meta_package()
    {
        Single("QV1005").Location.ShouldBe("Microsoft.AspNet.WebApi.WebHost 5.2.9");
    }

    [Fact]
    public void Flags_controller_name_ActionLink_calls_in_code_and_views_and_nothing_else()
    {
        // Helper code line 10 and view line 3. The view's 3-argument, 5-argument, null-third and named calls are left alone.
        Single("QV2011").Count.ShouldBe(2);
        Single("QV2011").Location.ShouldBe("OwinFeeds.Web/Helpers/NavLinks.cs:10");
        Single("QV2010").Count.ShouldBe(1);
    }
}
