using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

public class ProjectReferenceTests
{
    private static ScanResult Scan(params (string Path, string Xml)[] projects)
    {
        var dir = Directory.CreateTempSubdirectory("quelvo-refs-").FullName;
        try
        {
            foreach (var (path, xml) in projects)
            {
                var full = Path.Combine(dir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, xml);
            }

            return ScanPipeline.CreateDefault().Run(dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string Csproj(params string[] references) =>
        "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>"
        + string.Concat(references.Select(r => $"<ProjectReference Include=\"{r}\" />"))
        + "</ItemGroup></Project>";

    [Fact]
    public void Reads_the_legacy_shop_reference_relative_to_the_scanned_root()
    {
        var result = ScanPipeline.CreateDefault().Run(RepoPaths.Fixture("LegacyShop"));

        result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Web").ProjectReferences
            .ShouldBe(["LegacyShop.Domain/LegacyShop.Domain.csproj"]);
        result.Inventory.Projects.Single(p => p.Name == "LegacyShop.Domain").ProjectReferences.ShouldBeEmpty();
    }

    [Fact]
    public void Resolves_backslash_paths_keeps_unresolvable_ones_as_written_and_drops_duplicates()
    {
        var result = Scan(
            ("src/Web/Web.csproj", Csproj(@"..\Data\Data.csproj", @"..\..\lib\Shared.csproj", @"$(SolutionDir)Tools\Tools.csproj", "../Data/Data.csproj")),
            ("src/Data/Data.csproj", Csproj()));

        result.Inventory.Projects.Single(p => p.Name == "Web").ProjectReferences
            .ShouldBe(["src/Data/Data.csproj", "lib/Shared.csproj", "$(SolutionDir)Tools/Tools.csproj"]);
    }

    [Fact]
    public void Reports_a_reference_cycle()
    {
        var result = Scan(
            ("A/A.csproj", Csproj(@"..\B\B.csproj")),
            ("B/B.csproj", Csproj(@"..\A\A.csproj")),
            ("C/C.csproj", Csproj(@"..\A\A.csproj")));

        var finding = result.Findings.Single(f => f.RuleId == "QV0003");
        finding.Severity.ShouldBe(Severity.Medium);
        finding.ProjectPath.ShouldBe("A/A.csproj");
        finding.Message.ShouldContain("A, B.");
    }

    [Fact]
    public void Scanned_references_order_the_projects_when_path_order_is_wrong()
    {
        var result = Scan(
            ("A.Web/A.Web.csproj", Csproj(@"..\B.Lib\B.Lib.csproj")),
            ("B.Lib/B.Lib.csproj", Csproj(@"..\C.Core\C.CORE.csproj")),
            ("C.Core/C.Core.csproj", Csproj()));

        result.Inventory.Projects.Select(p => p.Name).ShouldBe(["A.Web", "B.Lib", "C.Core"]);
        ProjectOrder.Sort(result.Inventory.Projects).Select(p => p.Name).ShouldBe(["C.Core", "B.Lib", "A.Web"]);
    }

    [Fact]
    public void Stays_quiet_without_a_cycle()
    {
        Scan(("A/A.csproj", Csproj(@"..\B\B.csproj")), ("B/B.csproj", Csproj()))
            .Findings.ShouldNotContain(f => f.RuleId == "QV0003");
    }
}
