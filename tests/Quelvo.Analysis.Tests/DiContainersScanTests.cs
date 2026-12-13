using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// DI container web integration packages (ADR 0137): Ninject's are flagged Medium (registrations move to built-in DI),
/// Autofac's Low (the container is kept). The core packages, which run on modern .NET, are not flagged.
/// </summary>
public class DiContainersScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("DiContainers"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_the_integration_packages_once_per_project()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity, f.ProjectPath)).OrderBy(f => f.RuleId, StringComparer.Ordinal).ShouldBe(
        [
            ("QV1001", Severity.Medium, "DiContainers.Autofac/DiContainers.Autofac.csproj"),
            ("QV1001", Severity.Medium, "DiContainers.Ninject/DiContainers.Ninject.csproj"),
            ("QV1005", Severity.Medium, "DiContainers.Autofac/DiContainers.Autofac.csproj"),
            ("QV1012", Severity.Medium, "DiContainers.Ninject/DiContainers.Ninject.csproj"),
            ("QV1013", Severity.Low, "DiContainers.Autofac/DiContainers.Autofac.csproj"),
        ]);
    }

    [Fact]
    public void Ninject_is_found_in_packages_config_by_its_first_integration_package()
    {
        Single("QV1012").Location.ShouldBe("Ninject.MVC5 3.3.0");
        Single("QV1012").Message.ShouldContain("Microsoft.Extensions.DependencyInjection");
    }

    [Fact]
    public void Autofac_keeps_the_container()
    {
        Single("QV1013").Location.ShouldBe("Autofac.WebApi2 4.3.1");
        Single("QV1013").Message.ShouldContain("Autofac.Extensions.DependencyInjection");
    }

    [Fact]
    public void A_library_with_only_the_core_container_packages_gets_no_finding()
    {
        Result.Findings.ShouldNotContain(f => (f.ProjectPath ?? "").StartsWith("DiContainers.Core", StringComparison.Ordinal));
    }
}
