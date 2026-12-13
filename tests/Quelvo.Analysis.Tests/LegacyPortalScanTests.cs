using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>Rules for patterns that turned out to be common in real legacy apps: ELMAH, CAS, EDMX, aspx, JavaScriptSerializer, string-returning Web API actions.</summary>
public class LegacyPortalScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("LegacyPortal"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV3002", Severity.High),   // aspx views
            ("QV3003", Severity.High),   // Web Forms pages
            ("QV1001", Severity.Medium), // MVC 5
            ("QV1004", Severity.Medium), // EF6
            ("QV1007", Severity.Medium), // ELMAH
            ("QV1008", Severity.Medium), // CAS client
            ("QV2001", Severity.Medium), // HttpContext.Current (alias and #if)
            ("QV2002", Severity.Medium), // JavaScriptSerializer
            ("QV2003", Severity.Medium), // Web API action returning string
            ("QV2008", Severity.Medium), // controller class without the suffix
            ("QV3001", Severity.Medium), // EDMX
            ("QV4001", Severity.Medium), // machineKey
            ("QV4003", Severity.Medium), // HttpModules in Web.config
            ("QV4004", Severity.Medium), // forms authentication
            ("QV4005", Severity.Medium), // membership/role providers
            ("QV2012", Severity.Low),    // the Web Forms page's asp:Label (the view's asp:Content is not counted)
        ]);
    }

    [Fact]
    public void Elmah_packages_produce_one_finding_not_one_per_package()
    {
        Result.Inventory.Projects.Single().Packages.Count(p => p.Id.Contains("elmah", StringComparison.OrdinalIgnoreCase)).ShouldBe(2);
        Single("QV1007").Location.ShouldBe("elmah.corelibrary 1.2.2");
    }

    [Fact]
    public void Tells_aspx_views_from_web_forms_pages_by_code_behind()
    {
        Single("QV3002").Location.ShouldBe("LegacyPortal.Web/Views/Home/Index.aspx");
        Single("QV3003").Location.ShouldBe("LegacyPortal.Web/Reports/Summary.aspx");
    }

    [Fact]
    public void Counts_edmx_models_and_JavaScriptSerializer_uses()
    {
        Single("QV3001").Count.ShouldBe(1);
        Single("QV3001").Location.ShouldBe("LegacyPortal.Web/Models/Portal.edmx");

        Single("QV2002").Count.ShouldBe(2);
        Single("QV2002").Location.ShouldBe("LegacyPortal.Web/Helpers/JsonHelper.cs:10");
    }

    [Fact]
    public void Finds_HttpContext_Current_behind_an_alias_and_inside_conditional_compilation()
    {
        // Two uses through `using WebContext = System.Web.HttpContext;` and one inside `#if NET48`.
        Single("QV2001").Count.ShouldBe(3);
        Single("QV2001").Location.ShouldBe("LegacyPortal.Web/Helpers/Compat.cs:9");
    }

    [Fact]
    public void Reads_web_config_structure_without_values()
    {
        Single("QV4003").Count.ShouldBe(2);
        Single("QV4003").Message.ShouldContain("ErrorLog, CasAuthentication");
        Single("QV4005").Message.ShouldContain("membership, roleManager");

        // Names and counts only: no attribute values from the file end up in findings.
        Result.Findings.ShouldAllBe(f => !f.Message.Contains("AutoGenerate") && !f.Message.Contains("DefaultConnection"));
    }

    [Fact]
    public void Counts_controllers_and_actions_and_flags_large_ones_past_the_threshold()
    {
        var size = Result.Inventory.Projects.Single().Size.ShouldNotBeNull();
        size.Controllers.ShouldBe(2); // LookupController, and LookupArchive, which MVC 5 does not route to but ASP.NET Core would
        size.Actions.ShouldBe(4); // Get, GetAsync, GetIds, GetArchivedIds; the private helper is not an action
        size.LargestControllerLines.ShouldBe(26);
        Result.Findings.ShouldNotContain(f => f.RuleId == "QV2004");

        var strict = new ScanPipeline([new ProjectInventoryAnalyzer(), new ProjectSizeAnalyzer(largeControllerLines: 20)])
            .Run(RepoPaths.Fixture("LegacyPortal"));
        var large = strict.Findings.Single(f => f.RuleId == "QV2004");
        large.Count.ShouldBe(1);
        large.Location.ShouldBe("LegacyPortal.Web/Api/LookupController.cs");
    }

    [Fact]
    public void Flags_public_web_api_actions_that_return_string_and_nothing_else()
    {
        // Get() and GetAsync() are flagged; the object-returning action and the private helper are not.
        Single("QV2003").Count.ShouldBe(2);
        Single("QV2003").Location.ShouldBe("LegacyPortal.Web/Api/LookupController.cs:11");
    }

    [Fact]
    public void Flags_controller_classes_without_the_suffix()
    {
        Single("QV2008").Count.ShouldBe(1);
        Single("QV2008").Location.ShouldBe("LegacyPortal.Web/Api/LookupArchive.cs:8");
        Single("QV2008").Message.ShouldContain("[NonController]");
    }
}
