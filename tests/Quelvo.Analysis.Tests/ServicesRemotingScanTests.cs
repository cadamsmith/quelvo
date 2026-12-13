using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Services and remoting (ADR 0140): WCF hosting in code (QV2020) and in IIS (QV3006), ASMX (QV3007), Remoting (QV2021),
/// <c>AppDomain.CreateDomain</c> (QV2022), MSMQ (QV2023) and Workflow (QV2024). Generic names count only when the file
/// imports the framework's namespace or writes it out, so an app's own <c>MessageQueue</c> gets no finding.
/// </summary>
public class ServicesRemotingScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("ServicesRemoting"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV2020", Severity.High),   // WCF self-hosting
            ("QV2021", Severity.High),   // Remoting
            ("QV2022", Severity.High),   // AppDomain.CreateDomain
            ("QV2024", Severity.High),   // Workflow
            ("QV3006", Severity.High),   // .svc
            ("QV3007", Severity.High),   // .asmx
            ("QV2023", Severity.Medium), // MSMQ
        ]);
        Result.Findings.ShouldAllBe(f => f.ProjectPath == "Legacy.Services/Legacy.Services.csproj");
    }

    [Fact]
    public void Counts_ServiceHost_and_WebServiceHost_with_and_without_the_namespace()
    {
        Single("QV2020").Count.ShouldBe(2);
        Single("QV2020").Location.ShouldBe("Legacy.Services/Hosting/SelfHost.cs:9");
    }

    [Fact]
    public void Counts_remoting_calls_but_not_MarshalByRefObject()
    {
        Single("QV2021").Count.ShouldBe(3);
        Single("QV2021").Location.ShouldBe("Legacy.Services/Remoting/RemoteSetup.cs:18");
    }

    [Fact]
    public void Counts_CreateDomain_but_not_CurrentDomain()
    {
        Single("QV2022").Count.ShouldBe(1);
        Single("QV2022").Message.ShouldContain("AssemblyLoadContext");
    }

    [Fact]
    public void Counts_MSMQ_statics_and_creation_where_System_Messaging_is_imported()
    {
        Single("QV2023").Count.ShouldBe(3);
        Single("QV2023").Location.ShouldBe("Legacy.Services/Queues/OrderQueue.cs:12");
        Single("QV2023").Message.ShouldContain("MSMQ.Messaging");
    }

    [Fact]
    public void Counts_generic_activities_and_workflow_runners()
    {
        // ApproveOrder : CodeActivity<bool>, WorkflowInvoker.Invoke, new WorkflowApplication.
        Single("QV2024").Count.ShouldBe(3);
        Single("QV2024").Location.ShouldBe("Legacy.Services/Workflows/Approval.cs:6");
    }

    [Fact]
    public void Counts_svc_and_asmx_files_even_without_code_behind()
    {
        Single("QV3006").Location.ShouldBe("Legacy.Services/Orders.svc");
        Single("QV3007").Location.ShouldBe("Legacy.Services/Lookup.asmx"); // its class is in App_Code
    }

    [Fact]
    public void Own_MessageQueue_ServiceHost_and_CodeActivity_types_syndication_and_page_methods_get_no_finding()
    {
        Result.Findings.ShouldNotContain(f => (f.ProjectPath ?? "").StartsWith("Legacy.LookAlikes", StringComparison.Ordinal));
    }
}
