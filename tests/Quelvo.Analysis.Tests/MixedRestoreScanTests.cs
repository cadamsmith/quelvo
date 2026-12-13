using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Rules from the eShop MVC hand migration (#26): a stale packages.config beside &lt;PackageReference&gt; items,
/// BinaryFormatter, and the Html.ActionLink overload that changes meaning.
/// </summary>
public class MixedRestoreScanTests
{
    private static readonly ScanResult Result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("MixedRestore"));

    private static Finding Single(string ruleId) => Result.Findings.Single(f => f.RuleId == ruleId);

    [Fact]
    public void Flags_every_rule_once_worst_first()
    {
        Result.Findings.Select(f => (f.RuleId, f.Severity)).ShouldBe(
        [
            ("QV2009", Severity.High),   // BinaryFormatter that deserializes
            ("QV1001", Severity.Medium), // MVC 5
            ("QV1005", Severity.Medium), // Web API 2, through Microsoft.AspNet.WebApi.Core
            ("QV1009", Severity.Medium), // packages.config disagrees with <PackageReference>
            ("QV2010", Severity.Medium), // ActionLink with a null third argument
        ]);
    }

    [Fact]
    public void Trusts_PackageReference_items_over_a_stale_packages_config()
    {
        Result.Inventory.Projects.Single().Packages.Select(p => (p.Id, p.Version, p.Source)).ShouldBe(
        [
            ("Microsoft.AspNet.Mvc", "5.2.9", "PackageReference"),
            ("Microsoft.AspNet.WebApi.Core", "5.2.9", "PackageReference"),
            ("Newtonsoft.Json", "13.0.3", "PackageReference"),
        ]);

        // Antlr only in packages.config, WebApi.Core only in the project file, Newtonsoft.Json in both at different versions.
        var finding = Single("QV1009");
        finding.Count.ShouldBe(3);
        finding.Location.ShouldBe("Antlr 3.5.0.2 only in packages.config");
    }

    [Fact]
    public void Escalates_BinaryFormatter_to_high_when_it_deserializes()
    {
        var finding = Single("QV2009");
        finding.Count.ShouldBe(1); // one `new BinaryFormatter()`, in a field initializer
        finding.Location.ShouldBe("MixedRestore.Web/Helpers/PayloadWriter.cs:9");
        finding.Message.ShouldContain("deserializes");
    }

    [Fact]
    public void Flags_only_the_ActionLink_call_the_codemod_rewrites()
    {
        // The named call and the controller-name call on lines 4 and 5 are left alone.
        Single("QV2010").Count.ShouldBe(1);
        Single("QV2010").Location.ShouldBe("MixedRestore.Web/Views/Home/Index.cshtml:3");
    }

    [Theory]
    [InlineData("new BinaryFormatter().Serialize(stream, value);", Severity.Medium)]
    [InlineData("var f = new BinaryFormatter(); f.Serialize(stream, value);", Severity.Medium)]
    [InlineData("var f = new BinaryFormatter(); var o = f.Deserialize(stream);", Severity.High)]
    [InlineData("IFormatter f = new BinaryFormatter(); var o = f.Deserialize(stream);", Severity.High)]
    [InlineData("var o = new BinaryFormatter().Deserialize(stream);", Severity.High)]
    [InlineData("var f = new BinaryFormatter(); var o = JsonSerializer.Deserialize<object>(\"{}\");", Severity.Medium)]
    public void BinaryFormatter_is_high_only_when_a_formatter_deserializes(string body, Severity expected)
    {
        var finding = ScanSingleFile($$"""
            public class Payloads
            {
                public void Run(System.IO.Stream stream, object value)
                {
                    {{body}}
                }
            }
            """).Single(f => f.RuleId == "QV2009");

        finding.Severity.ShouldBe(expected);
    }

    [Fact]
    public void Deserialize_through_a_parameter_typed_BinaryFormatter_escalates()
    {
        ScanSingleFile("""
            public class Payloads
            {
                public object Read(BinaryFormatter formatter, System.IO.Stream stream) => formatter.Deserialize(stream);
                public void Make() => new BinaryFormatter();
            }
            """).Single(f => f.RuleId == "QV2009").Severity.ShouldBe(Severity.High);
    }

    private static IReadOnlyList<Finding> ScanSingleFile(string code)
    {
        var dir = Directory.CreateTempSubdirectory("quelvo-scan-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(dir.FullName, "Payloads.cs"), code);
            return ScanPipeline.CreateDefault().Run(dir.FullName).Findings;
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
