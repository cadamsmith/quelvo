using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Web Forms assessment beyond the page count (ADR 0136): server controls by kind, ViewState in code, UpdatePanels,
/// data-source controls, user controls and master pages.
/// </summary>
public class LegacyWebFormsScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("LegacyWebForms"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV2014", Severity.High),   // UpdatePanel
            ("QV2015", Severity.High),   // data-source controls
            ("QV3003", Severity.High),   // Web Forms pages
            ("QV2013", Severity.Medium), // ViewState in code
            ("QV3004", Severity.Medium), // user controls
            ("QV2012", Severity.Low),    // server controls
            ("QV3005", Severity.Low),    // master pages
        ]);
    }

    [Fact]
    public void Counts_server_controls_by_kind_ignoring_case_and_server_comments_but_not_html_comments()
    {
        // Content and ContentPlaceHolder are not counted; the ObjectDataSource inside <%-- --%> never runs;
        // the Label inside <!-- --> still does; asp:textbox is a TextBox; BoundField has no runat="server" and is not a control;
        // the GridView's runat comes after a quoted value holding '>'.
        var controls = Single("QV2012");
        controls.Count.ShouldBe(10);
        controls.Location.ShouldBe("LegacyWebForms.Web/Controls/Totals.ascx:3");
        controls.Message.ShouldContain("By kind: Button 2, Label 2, TextBox 2, GridView 1, ScriptManager 1, SqlDataSource 1, UpdatePanel 1.");
    }

    [Fact]
    public void Counts_ViewState_element_access_with_and_without_this()
    {
        Single("QV2013").Count.ShouldBe(3);
        Single("QV2013").Location.ShouldBe("LegacyWebForms.Web/Orders/Edit.aspx.cs:13");
    }

    [Fact]
    public void Flags_update_panels_and_live_data_source_controls_only()
    {
        Single("QV2014").Count.ShouldBe(1);
        Single("QV2014").Location.ShouldBe("LegacyWebForms.Web/Orders/List.aspx:8");

        Single("QV2015").Count.ShouldBe(1);
        Single("QV2015").Location.ShouldBe("LegacyWebForms.Web/Orders/List.aspx:19");
    }

    [Fact]
    public void Counts_user_controls_and_master_pages_with_code_behind_only()
    {
        // Partials/Banner.ascx has no code-behind: an MVC partial on the Web Forms view engine, not a user control.
        Single("QV3004").Count.ShouldBe(1);
        Single("QV3004").Location.ShouldBe("LegacyWebForms.Web/Controls/Totals.ascx");

        // Site.Master is found whatever the OS's file-name casing rules.
        Single("QV3005").Count.ShouldBe(1);
        Single("QV3005").Location.ShouldBe("LegacyWebForms.Web/Site.Master");

        Single("QV3003").Count.ShouldBe(2);
    }

    [Fact]
    public void Findings_name_controls_and_counts_but_no_markup_values()
    {
        Result.Findings.ShouldAllBe(f => !f.Message.Contains("OrdersDb") && !f.Message.Contains("SELECT"));
    }
}
