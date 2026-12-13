using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// ASP.NET Dynamic Data (QV3008, ADR 0224): reported once as not migrated, and its templates and code left out of the
/// Web Forms rules, which would otherwise ask for them to be rewritten.
/// </summary>
public class DynamicDataScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("DynamicDataAdmin"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Reports_the_dynamic_data_folder_as_not_migrated()
    {
        Single("QV3008").Severity.ShouldBe(Severity.High);
        Single("QV3008").Count.ShouldBe(2);
        Single("QV3008").Location.ShouldBe("Ledger.Admin/Scaffold/PageTemplates/List.aspx");
        Single("QV3008").Message.ShouldContain("not migrate");
    }

    [Fact]
    public void Leaves_its_templates_out_of_the_web_forms_rules()
    {
        Single("QV3003").Count.ShouldBe(1); // Default.aspx only
        Single("QV2012").Count.ShouldBe(1); // Default.aspx's Label, not the templates' controls
        Result.Findings.ShouldNotContain(f => f.RuleId == "QV3004"); // the field template is not a user control to rewrite
        Result.Findings.ShouldNotContain(f => f.RuleId == "QV2013"); // ViewState in a page template
        Result.Findings.ShouldNotContain(f => f.RuleId == "QV2014"); // UpdatePanel in a page template
    }
}
