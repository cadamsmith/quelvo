using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Windows-only APIs (ADR 0138): registry (QV2016), event log (QV2017), WMI (QV2018) and COM interop in code (QV2019),
/// and <c>&lt;COMReference&gt;</c> items, which stop <c>dotnet build</c> (QV0004). Look-alike names get no finding.
/// </summary>
public class WindowsApisScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("WindowsApis"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity, f.ProjectPath)).ShouldBe(
        [
            ("QV0004", Severity.High, "WindowsApis.Web/WindowsApis.Web.csproj"),   // COMReference
            ("QV2016", Severity.Medium, "WindowsApis.Web/WindowsApis.Web.csproj"), // registry
            ("QV2018", Severity.Medium, "WindowsApis.Web/WindowsApis.Web.csproj"), // WMI
            ("QV2019", Severity.Medium, "WindowsApis.Web/WindowsApis.Web.csproj"), // COM interop in code
            ("QV2017", Severity.Low, "WindowsApis.Web/WindowsApis.Web.csproj"),    // event log
        ]);
    }

    [Fact]
    public void Counts_root_keys_GetValue_and_OpenBaseKey_with_and_without_the_namespace()
    {
        Single("QV2016").Count.ShouldBe(3);
        Single("QV2016").Location.ShouldBe("WindowsApis.Web/Settings/RegistrySettings.cs:10");
        Single("QV2016").Message.ShouldContain("net10.0-windows");
    }

    [Fact]
    public void Counts_event_log_statics_and_creation_but_not_instance_calls()
    {
        Single("QV2017").Count.ShouldBe(3);
        Single("QV2017").Location.ShouldBe("WindowsApis.Web/Diagnostics/AuditLog.cs:12");
        Single("QV2017").Message.ShouldContain("ILogger");
    }

    [Fact]
    public void Counts_WMI_objects_created_in_code()
    {
        Single("QV2018").Count.ShouldBe(2);
        Single("QV2018").Location.ShouldBe("WindowsApis.Web/Diagnostics/ServerInfo.cs:10");
    }

    [Fact]
    public void Counts_ComImport_ProgID_lookups_and_ReleaseComObject()
    {
        Single("QV2019").Count.ShouldBe(3);
        Single("QV2019").Location.ShouldBe("WindowsApis.Web/Printing/LabelPrinter.cs:7");
    }

    [Fact]
    public void Flags_COM_references_in_the_project_file_by_name()
    {
        Single("QV0004").Count.ShouldBe(1);
        Single("QV0004").Location.ShouldBe("ContosoLabelPrinter");
        Single("QV0004").Title.ShouldContain("MSB4803");
        Single("QV0004").Message.ShouldContain("tlbimp");
    }

    [Fact]
    public void A_StructureMap_style_Registry_and_an_unused_System_Management_reference_get_no_finding()
    {
        Result.Findings.ShouldNotContain(f => (f.ProjectPath ?? "").StartsWith("WindowsApis.Core", StringComparison.Ordinal));
    }
}
