using System.Security.Cryptography;
using Quelvo.Codemods;
using Quelvo.Evals;

namespace Quelvo.Evals.Tests;

public sealed class WideTierCheckTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-widetier-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Appends a marker every time, so applying it twice never equals applying it once.</summary>
    private sealed class AppendingCodemod : ICodemod
    {
        public string Name => "appending";

        public bool CanApply(CodemodFile file) => file.Path.EndsWith(".cs", StringComparison.Ordinal);

        public CodemodFile Apply(CodemodFile file) => file with { Content = file.Content + "// again\n" };
    }

    private sealed class ThrowingCodemod : ICodemod
    {
        public string Name => "throwing";

        public bool CanApply(CodemodFile file) => file.Path.EndsWith(".cs", StringComparison.Ordinal);

        public CodemodFile Apply(CodemodFile file) => throw new InvalidOperationException("boom in " + file.Path);
    }

    /// <summary>Adds a new numbered file on every run, so its output is never a fixed point.</summary>
    private sealed class GrowingProjectCodemod : IProjectCodemod
    {
        public string Name => "growing";

        public bool CanApply(ProjectSnapshot project) => true;

        public ProjectChanges Apply(ProjectSnapshot project) =>
            new(new Dictionary<string, string?> { [$"extra{project.Files.Count}.txt"] = "x" }, ["a note"]);
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Default_pipeline_runs_every_codemod_with_project_format_first()
    {
        var codemodTypes = typeof(ICodemod).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                && (typeof(ICodemod).IsAssignableFrom(t) || typeof(IProjectCodemod).IsAssignableFrom(t)))
            .Select(t => t.FullName)
            .Order(StringComparer.Ordinal);

        var inPipeline = WideTierCheck.DefaultPipeline
            .Select(s => ((object?)s.FileCodemod ?? s.ProjectCodemod)!.GetType().FullName)
            .Order(StringComparer.Ordinal);

        inPipeline.ShouldBe(codemodTypes);
        // static-files-wwwroot reads the old project's Content items, so it goes just before the conversion drops them.
        WideTierCheck.DefaultPipeline[0].Name.ShouldBe("static-files-wwwroot");
        WideTierCheck.DefaultPipeline[1].Name.ShouldBe("sdk-style-conversion");
    }

    [Fact]
    public void A_file_codemod_that_is_not_idempotent_fails_the_check()
    {
        Write("App/Home.cs", "class Home {}\n");

        var report = new WideTierCheck([CodemodStep.Of(new AppendingCodemod())]).Run(_root);

        report.Passed.ShouldBeFalse();
        report.Alone[0].Changed.ShouldBe(1);
        report.Failures.Count.ShouldBe(2); // once alone, once chained
        report.Failures[0].ShouldSatisfyAllConditions(
            f => f.Kind.ShouldBe(CheckFailure.NotIdempotent),
            f => f.Path.ShouldBe("App/Home.cs"),
            f => f.Detail.ShouldContain("line 3"));
    }

    [Fact]
    public void A_codemod_that_throws_is_reported_per_file_and_the_run_continues()
    {
        Write("A.cs", "class A {}\n");
        Write("B.cs", "class B {}\n");

        var report = new WideTierCheck([CodemodStep.Of(new ThrowingCodemod()), CodemodStep.Of(new NonControllerCodemod())]).Run(_root);

        report.Passed.ShouldBeFalse();
        report.Alone[0].Failures.Select(f => f.Path).ShouldBe(["A.cs", "B.cs"]);
        report.Alone[0].Failures.ShouldAllBe(f => f.Kind == CheckFailure.Threw && f.Detail.StartsWith("InvalidOperationException: boom", StringComparison.Ordinal));
        report.Alone[1].Codemod.ShouldBe("non-controller");
        report.Alone[1].Failures.ShouldBeEmpty();
    }

    [Fact]
    public void A_project_codemod_that_is_not_idempotent_fails_the_check()
    {
        Write("Web/Web.csproj", "<Project />");

        var report = new WideTierCheck([CodemodStep.Of(new GrowingProjectCodemod())]).Run(_root);

        report.Passed.ShouldBeFalse();
        report.Alone[0].ShouldSatisfyAllConditions(
            s => s.Applicable.ShouldBe(1),
            s => s.Changed.ShouldBe(1),
            s => s.Notes.ShouldBe(1));
        report.Failures[0].ShouldSatisfyAllConditions(
            f => f.Kind.ShouldBe(CheckFailure.NotIdempotent),
            f => f.Path.ShouldBe("Web/Web.csproj"),
            f => f.Detail.ShouldBe("changed again: extra2.txt"));
    }

    [Fact]
    public void Project_codemod_changes_and_deletions_carry_into_the_next_step()
    {
        var shop = RepoPaths.Fixture("LegacyShop");
        var tree = WideTierCheck.LoadTree(shop);
        tree.Keys.ShouldContain(k => k.EndsWith("packages.config", StringComparison.Ordinal));

        var (converted, result) = WideTierCheck.RunStep(tree, CodemodStep.Of(new SdkStyleConversionCodemod()));

        result.Changed.ShouldBeGreaterThan(0);
        converted.Keys.ShouldNotContain(k => k.EndsWith("packages.config", StringComparison.Ordinal));
        WideTierCheck.RunStep(converted, CodemodStep.Of(new TfmBumpCodemod())).Result.Changed.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Default_check_passes_on_a_legacy_fixture_and_never_writes_to_it()
    {
        var shop = RepoPaths.Fixture("LegacyShop");
        var before = Hashes(shop);

        var report = WideTierCheck.CreateDefault().Run(shop);

        report.Passed.ShouldBeTrue();
        report.Scan.Findings.ShouldBeGreaterThan(0);
        report.Alone.Single(s => s.Codemod == "tfm-bump").Changed.ShouldBe(0);
        report.Chained.Single(s => s.Codemod == "tfm-bump").Changed.ShouldBeGreaterThan(0);
        Hashes(shop).ShouldBe(before);
    }

    [Fact]
    public void Tree_skips_build_output_keeps_source_folders_named_packages_and_blanks_binary_files()
    {
        Write("Web/bin/Web.dll", "x");
        Write("Web/obj/project.assets.json", "{}");
        Write("Web/Views/Packages/Index.cshtml", "<p>hi</p>");
        File.WriteAllBytes(Path.Combine(_root, "Web", "logo.png"), [0x89, 0x50, 0x00, 0x47]);
        File.WriteAllBytes(Path.Combine(_root, "Web", "Bom.cs"), [0xEF, 0xBB, 0xBF, (byte)'c']);

        var tree = WideTierCheck.LoadTree(_root);

        tree.Keys.ShouldBe(["Web/Bom.cs", "Web/Views/Packages/Index.cshtml", "Web/logo.png"]);
        tree["Web/logo.png"].ShouldBe("");
        tree["Web/Bom.cs"].ShouldBe("c");
    }

    [Fact]
    public void Report_serializes_with_its_verdict()
    {
        Write("A.cs", "class A {}\n");

        var json = WideTierCheck.CreateDefault().Run(_root).ToJson();

        json.ShouldContain("\"passed\": true");
        json.ShouldContain("\"chained\"");
    }

    private static Dictionary<string, string> Hashes(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
}
