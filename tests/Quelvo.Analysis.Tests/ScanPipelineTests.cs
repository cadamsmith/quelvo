using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

public class ScanPipelineTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("LegacyShop"));

    [Fact]
    public void Finds_the_solution_and_both_projects()
    {
        Result.Inventory.Solutions.ShouldBe(["LegacyShop.sln"]);
        Result.Inventory.Projects.Select(p => p.Name).ShouldBe(["LegacyShop.Domain", "LegacyShop.Web"]);
    }

    [Fact]
    public void Classifies_old_style_and_sdk_style_projects_with_their_frameworks()
    {
        var web = Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Web");
        web.Format.ShouldBe(ProjectFormat.OldStyle);
        web.TargetFrameworks.ShouldBe(["v4.7.2"]);

        var domain = Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Domain");
        domain.Format.ShouldBe(ProjectFormat.SdkStyle);
        domain.TargetFrameworks.ShouldBe(["netstandard2.0"]);
    }

    [Fact]
    public void Reads_packages_config_and_package_references()
    {
        var web = Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Web");
        web.Packages.Count.ShouldBe(7);
        web.Packages.ShouldContain(new PackageInfo("Unity.Mvc5", "1.4.0", "packages.config"));

        Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Domain").Packages
            .ShouldBe([new PackageInfo("Newtonsoft.Json", "12.0.2", "PackageReference")]);
    }

    [Fact]
    public void Flags_known_blockers_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV1002", Severity.High),   // Unity.Mvc5
            ("QV1001", Severity.Medium), // MVC 5
            ("QV1004", Severity.Medium), // EF6
            ("QV2001", Severity.Medium), // HttpContext.Current
            ("QV2005", Severity.Medium), // child actions in views
            ("QV4004", Severity.Medium), // forms authentication in Web.config
            ("QV1003", Severity.Low),    // bundling package
            ("QV2006", Severity.Low),    // Scripts.Render/Styles.Render in views
            ("QV2007", Severity.Low),    // ConfigurationManager
            ("QV4002", Severity.Low),    // config transforms
        ]);
    }

    [Fact]
    public void Counts_HttpContext_Current_in_code_and_in_views()
    {
        // Two uses in the controller (Roslyn) and one in a Razor view (text).
        var finding = Result.Findings.Single(f => f.RuleId == "QV2001");
        finding.Count.ShouldBe(3);
        finding.Location.ShouldBe("LegacyShop.Web/Controllers/OrdersController.cs:11");
    }

    [Fact]
    public void Counts_view_patterns_and_config_transforms()
    {
        Result.Findings.Single(f => f.RuleId == "QV2005").Location.ShouldBe("LegacyShop.Web/Views/Orders/Index.cshtml:6");
        Result.Findings.Single(f => f.RuleId == "QV2006").Count.ShouldBe(2); // one Styles.Render, one Scripts.Render
        Result.Findings.Single(f => f.RuleId == "QV4002").Count.ShouldBe(2); // Web.Debug.config, Web.Release.config
    }

    [Fact]
    public void Measures_project_size()
    {
        var web = Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Web").Size.ShouldNotBeNull();
        web.SourceFiles.ShouldBe(2);
        web.Views.ShouldBe(1);
        web.Controllers.ShouldBe(1);
        web.Actions.ShouldBe(1);
        web.LargestControllerLines.ShouldBe(10);

        var domain = Result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Domain").Size.ShouldNotBeNull();
        domain.Controllers.ShouldBe(0);
        domain.SourceLines.ShouldBe(9);
    }
}
