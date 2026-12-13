using System.Text;
using System.Text.Json;
using Quelvo.Agent;
using Quelvo.Codemods;
using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Cli.Tests;

/// <summary><c>quelvo migrate</c> on a temp copy of the LegacyShop fixture, so the fixture itself is never changed.</summary>
public sealed class MigrateCommandTests : IDisposable
{
    private static readonly byte[] Binary = [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02, 0xFF];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "quelvo-migrate-" + Guid.NewGuid().ToString("N"));

    public MigrateCommandTests()
    {
        Copy(RepoPaths.Fixture("LegacyShop"), _root);
        File.WriteAllBytes(Path.Combine(_root, "LegacyShop.Web", "logo.png"), Binary);

        // A restored packages.config package next to the solution: its content files look like source but are not ours.
        var package = Path.Combine(_root, "packages", "Example.Package.1.0.0");
        Directory.CreateDirectory(Path.Combine(package, "content"));
        File.WriteAllBytes(Path.Combine(package, "Example.Package.1.0.0.nupkg"), Binary);
        File.WriteAllText(Path.Combine(package, "content", "HomeController.cs"), ControllerSource("Example"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public void Migrate_rewrites_the_projects_in_place_and_says_it_ran_codemods_only()
    {
        var (exitCode, output, error) = Run("migrate", _root);

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain("Migrated in place");
        output.ShouldContain("Codemods only");
        output.ShouldContain("sdk-style-conversion");
        output.ShouldContain("A LegacyShop.Web/appsettings.json");
        File.ReadAllText(Path.Combine(_root, "LegacyShop.Web", "LegacyShop.Web.csproj")).ShouldContain("Sdk=\"Microsoft.NET.Sdk.Web\"");
        File.Exists(Path.Combine(_root, "LegacyShop.Web", "appsettings.json")).ShouldBeTrue();
    }

    [Fact]
    public void A_ported_package_moves_its_references_to_the_given_version()
    {
        var (exitCode, _, error) = Run("migrate", _root, "--package", "Newtonsoft.Json=14.0.0");

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        File.ReadAllText(Path.Combine(_root, "LegacyShop.Web", "LegacyShop.Web.csproj"))
            .ShouldContain("<PackageReference Include=\"Newtonsoft.Json\" Version=\"14.0.0\" />");
    }

    [Theory]
    [InlineData("Newtonsoft.Json")]
    [InlineData("=1.0.0")]
    [InlineData("Newtonsoft.Json=")]
    public void A_package_without_id_and_version_is_refused_before_anything_changes(string package)
    {
        var before = Snapshot(_root);

        var (exitCode, _, error) = Run("migrate", _root, "--package", package);

        exitCode.ShouldBe(1);
        error.ShouldContain("--package needs Id=Version");
        Snapshot(_root).ShouldBe(before);
    }

    [Fact]
    public void A_second_run_changes_nothing()
    {
        Run("migrate", _root).ExitCode.ShouldBe(0);
        var after = Snapshot(_root);

        var (exitCode, output, _) = Run("migrate", _root, "--json");

        exitCode.ShouldBe(0);
        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("files").GetArrayLength().ShouldBe(0);
        Snapshot(_root).ShouldBe(after);
    }

    [Fact]
    public void Dry_run_writes_nothing_but_lists_the_changes()
    {
        var before = Snapshot(_root);

        var (exitCode, output, _) = Run("migrate", _root, "--dry-run", "--json");

        exitCode.ShouldBe(0);
        Snapshot(_root).ShouldBe(before);
        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("dryRun").GetBoolean().ShouldBeTrue();
        json.RootElement.GetProperty("files").EnumerateArray()
            .ShouldContain(f => f.GetProperty("path").GetString() == "LegacyShop.Web/appsettings.json"
                && f.GetProperty("kind").GetString() == "Added");
        json.RootElement.GetProperty("steps").GetArrayLength().ShouldBe(CodemodPipeline.Default.Count);
    }

    [Fact]
    public void Binary_files_and_restored_packages_are_left_byte_for_byte()
    {
        var packageFile = Path.Combine(_root, "packages", "Example.Package.1.0.0", "content", "HomeController.cs");
        var packageBefore = File.ReadAllBytes(packageFile);

        var (_, output, _) = Run("migrate", _root);

        File.ReadAllBytes(Path.Combine(_root, "LegacyShop.Web", "logo.png")).ShouldBe(Binary);
        File.ReadAllBytes(packageFile).ShouldBe(packageBefore);
        output.ShouldContain("SKIPPED (restored packages)");
        output.ShouldContain("  packages");
    }

    [Fact]
    public void A_source_folder_named_packages_is_migrated()
    {
        // NuGet Gallery has Views/Packages: no .nupkg inside, so it is source, even with a solution in the repo.
        var source = Path.Combine(_root, "LegacyShop.Web", "Packages", "PackagesController.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(source, ControllerSource("Packages"));

        Run("migrate", _root).ExitCode.ShouldBe(0);

        File.ReadAllText(source).ShouldContain("using Microsoft.AspNetCore.Mvc;");
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_reported_and_the_rest_are_written()
    {
        var controller = Path.Combine(_root, "LegacyShop.Web", "Controllers", "OrdersController.cs");
        var before = File.ReadAllBytes(controller);
        File.SetAttributes(controller, FileAttributes.ReadOnly);
        try
        {
            var (exitCode, output, _) = Run("migrate", _root);

            exitCode.ShouldBe(1);
            output.ShouldContain("M LegacyShop.Web/Controllers/OrdersController.cs   NOT WRITTEN: UnauthorizedAccessException");
            File.ReadAllBytes(controller).ShouldBe(before);
            File.Exists(Path.Combine(_root, "LegacyShop.Web", "appsettings.json")).ShouldBeTrue();
        }
        finally
        {
            File.SetAttributes(controller, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_changed_file_keeps_its_byte_order_mark_and_a_latin1_file_keeps_its_bytes()
    {
        var controllers = Path.Combine(_root, "LegacyShop.Web", "Controllers");
        var bomFile = Path.Combine(controllers, "BomController.cs");
        File.WriteAllText(bomFile, ControllerSource("Bom"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var latin1File = Path.Combine(controllers, "CafeController.cs");
        var latin1Source = ControllerSource("Cafe").Replace("// Home", "// Café (Windows-1252)", StringComparison.Ordinal);
        File.WriteAllBytes(latin1File, Encoding.Latin1.GetBytes(latin1Source));

        var (exitCode, output, _) = Run("migrate", _root);

        exitCode.ShouldBe(0);
        var bomBytes = File.ReadAllBytes(bomFile);
        bomBytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        Encoding.UTF8.GetString(bomBytes, 3, bomBytes.Length - 3).ShouldContain("using Microsoft.AspNetCore.Mvc;");

        var latin1After = Encoding.Latin1.GetString(File.ReadAllBytes(latin1File));
        latin1After.ShouldContain("using Microsoft.AspNetCore.Mvc;");
        latin1After.ShouldContain("// Café (Windows-1252)");
        output.ShouldContain("NOT UTF-8");
        output.ShouldContain("LegacyShop.Web/Controllers/CafeController.cs");
    }

    [Fact]
    public void Migrate_fails_cleanly_on_a_missing_path()
    {
        var (exitCode, _, error) = Run("migrate", Path.Combine(_root, "does-not-exist"));

        exitCode.ShouldBe(1);
        error.ShouldContain("Path not found");
    }

    private static string ControllerSource(string name) => $$"""
        using System.Web.Mvc;

        namespace LegacyShop.Web.Controllers
        {
            // Home
            public class {{name}}Controller : Controller
            {
                public ActionResult Index() => View();
            }
        }

        """;

    /// <summary>Answers builds in turn (repeating the last) and tests as told; records what it was asked.</summary>
    private sealed class FakeBuilder(TestOutcome? tests, params BuildOutcome[] builds) : IAppBuilder
    {
        public int Builds { get; private set; }

        public string? TestResults { get; private set; }

        public Task<BuildOutcome> BuildAsync(string appFolder, IReadOnlyDictionary<string, string>? environment = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(builds[Math.Min(Builds++, builds.Length - 1)]);

        public Task<BuildOutcome> PackAsync(string project, string version, string output, IReadOnlyDictionary<string, string>? environment = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<TestOutcome> TestAsync(string appFolder, string resultsFolder, IReadOnlyDictionary<string, string>? environment = null,
            CancellationToken cancellationToken = default)
        {
            TestResults = resultsFolder;
            return Task.FromResult(tests ?? new TestOutcome(["LegacyShop.sln"], null));
        }
    }

    private static readonly BuildOutcome Clean = new(true, ["LegacyShop.sln"], []);

    private async Task<(int ExitCode, string Output, string Error)> Build(FakeBuilder builder, bool json = false)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await MigrateCommand.RunAsync(_root, dryRun: false, json, output, error, build: true, builder: builder,
            cancellationToken: TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public void Build_cannot_be_combined_with_a_dry_run_and_changes_nothing()
    {
        var before = Snapshot(_root);

        var (exitCode, _, error) = Run("migrate", _root, "--build", "--dry-run");

        exitCode.ShouldBe(1);
        error.ShouldContain("cannot be combined with --dry-run");
        Snapshot(_root).ShouldBe(before);
    }

    [Fact]
    public void Without_build_it_says_how_to_build()
    {
        Run("migrate", _root).Output.ShouldContain("Codemods only: add --build to build, fix what it can and run the tests.");
    }

    [Fact]
    public async Task A_clean_build_with_passing_tests_exits_0_and_reports_them()
    {
        var builder = new FakeBuilder(new TestOutcome(["LegacyShop.sln"], new TestCounts(5, 4, 4, 0, [])), Clean);

        var (exitCode, output, error) = await Build(builder);

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain("Codemods, then build → fix and the tests.");
        output.ShouldContain("  Built after 1 build(s).");
        output.ShouldContain("  Tests: 4 of 4 passed, 1 skipped");
        builder.TestResults.ShouldNotBeNull().ShouldNotStartWith(_root);
        Directory.Exists(builder.TestResults).ShouldBeFalse();
    }

    [Fact]
    public async Task A_build_that_fails_exits_1_and_lists_the_errors_left_by_code()
    {
        BuildError[] errors =
        [
            new("NU1701", "LegacyShop.Web/LegacyShop.Web.csproj", "LegacyShop.Web/LegacyShop.Web.csproj", null, "Package 'Owin 1.0.0' was restored using '.NETFramework'"),
            new("CS0246", "LegacyShop.Web/LegacyShop.Web.csproj", "LegacyShop.Web/Global.asax.cs", 12, "The type or namespace name 'HttpApplication' could not be found"),
        ];
        var builder = new FakeBuilder(null, new BuildOutcome(false, ["LegacyShop.sln"], errors));

        var (exitCode, output, _) = await Build(builder);

        exitCode.ShouldBe(1);
        builder.TestResults.ShouldBeNull();
        output.ShouldContain($"  Not built after 1 build(s): {BuildFixLoop.NoFixerApplies}.");
        output.ShouldContain("  Errors left: 2 distinct");
        output.ShouldContain("    NU1701 x1");
        output.ShouldContain("      LegacyShop.Web/Global.asax.cs(12): The type or namespace name 'HttpApplication' could not be found");
        output.ShouldContain("  Tests: not run: the build failed");
    }

    [Fact]
    public async Task Failed_tests_exit_1_and_are_named()
    {
        var builder = new FakeBuilder(new TestOutcome(["LegacyShop.sln"], new TestCounts(3, 3, 1, 2, ["Prices_round", "Slots_fill"])), Clean);

        var (exitCode, output, _) = await Build(builder);

        exitCode.ShouldBe(1);
        output.ShouldContain("  Tests: 2 of 3 failed: Prices_round, Slots_fill");
    }

    [Fact]
    public async Task No_test_projects_is_not_a_failure()
    {
        var (exitCode, output, _) = await Build(new FakeBuilder(null, Clean));

        exitCode.ShouldBe(0);
        output.ShouldContain("  Tests: none: no test projects");
    }

    [Fact]
    public async Task A_test_project_whose_tests_did_not_run_exits_1()
    {
        var tests = Path.Combine(_root, "LegacyShop.Tests");
        Directory.CreateDirectory(tests);
        File.WriteAllText(Path.Combine(tests, "LegacyShop.Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n"
            + "    <PackageReference Include=\"xunit\" Version=\"2.9.3\" />\n  </ItemGroup>\n</Project>\n");

        var (exitCode, output, _) = await Build(new FakeBuilder(null, Clean));

        exitCode.ShouldBe(1);
        output.ShouldContain("  Tests: 1 test project(s), but dotnet test ran no tests (no test SDK or adapter it can run)");
    }

    [Fact]
    public async Task Json_carries_the_build_result()
    {
        var (_, output, _) = await Build(new FakeBuilder(new TestOutcome(["LegacyShop.sln"], new TestCounts(2, 2, 2, 0, [])), Clean), json: true);

        var build = JsonDocument.Parse(output).RootElement.GetProperty("build");
        build.GetProperty("built").GetBoolean().ShouldBeTrue();
        build.GetProperty("stopReason").GetString().ShouldBe(BuildFixLoop.Built);
        build.GetProperty("tests").GetProperty("passed").GetInt32().ShouldBe(2);
        build.GetProperty("testsOk").GetBoolean().ShouldBeTrue();
    }

    private static Dictionary<string, string> Snapshot(string root) => Directory
        .EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToBase64String(File.ReadAllBytes(f)));

    private static void Copy(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }
}
