using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

public class ModernTargetTests
{
    private static ScanResult ScanProject(string targetFrameworkXml)
    {
        var dir = Directory.CreateTempSubdirectory("quelvo-tfm-").FullName;
        try
        {
            File.WriteAllText(
                Path.Combine(dir, "App.csproj"),
                $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup>{targetFrameworkXml}</PropertyGroup></Project>");
            return ScanPipeline.CreateDefault().Run(dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("<TargetFramework>net6.0</TargetFramework>", "net6.0")]
    [InlineData("<TargetFramework>net8.0-windows</TargetFramework>", "net8.0-windows")]
    [InlineData("<TargetFrameworks>net48;net8.0</TargetFrameworks>", "net8.0")]
    public void Says_so_when_a_project_is_already_on_modern_dotnet_but_behind_the_target(string xml, string expected)
    {
        var finding = ScanProject(xml).Findings.Single(f => f.RuleId == "QV0002");
        finding.Severity.ShouldBe(Severity.Low);
        finding.Location.ShouldBe(expected);
    }

    [Theory]
    [InlineData("<TargetFramework>net10.0</TargetFramework>")]
    [InlineData("<TargetFramework>net48</TargetFramework>")]
    [InlineData("<TargetFramework>netstandard2.0</TargetFramework>")]
    public void Stays_quiet_for_the_target_itself_and_for_framework_or_netstandard(string xml)
    {
        ScanProject(xml).Findings.ShouldNotContain(f => f.RuleId == "QV0002");
    }
}
