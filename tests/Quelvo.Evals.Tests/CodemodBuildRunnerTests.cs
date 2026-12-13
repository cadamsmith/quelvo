using System.Diagnostics;
using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Evals.Tests;

/// <summary>
/// The codemods-then-build runner (ADR 0074), on a throwaway git repo holding a copy of a synthetic fixture.
/// The build is faked: these tests need no SDK build, network or quelvo-corpus checkout.
/// </summary>
public sealed class CodemodBuildRunnerTests : IDisposable
{
    private const string AppPath = "apps/LegacyShop";

    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-evalrunner-").FullName;

    public CodemodBuildRunnerTests()
    {
        Clone = Path.Combine(_root, "corpus");
        Work = Path.Combine(_root, "work");
        Directory.CreateDirectory(Work);
        CopyDirectory(RepoPaths.Fixture("LegacyShop"), Path.Combine(Clone, "apps", "LegacyShop"));
        File.WriteAllText(Path.Combine(Clone, "README.md"), "synthetic corpus for a test\n");
        Directory.CreateDirectory(Path.Combine(Clone, "libs", "Widget"));
        Directory.CreateDirectory(Path.Combine(Clone, "libs", "feed"));
        File.WriteAllText(Path.Combine(Clone, "libs", "feed", "README.md"), "stands in for a private feed\n");
        File.WriteAllText(Path.Combine(Clone, "libs", "Widget", "Widget.csproj"),
            "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n  <PropertyGroup>\n    <OutputType>Library</OutputType>\n"
            + "    <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>\n  </PropertyGroup>\n</Project>\n");
        Git("init", "-q");
        Git("add", "-A");
        Git("commit", "-q", "-m", "fixture");
        Commit = Git("rev-parse", "HEAD").Trim();
    }

    private string Clone { get; }

    private string Work { get; }

    private string Commit { get; }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Records what the app folder looked like when the build was asked for, and answers as told.</summary>
    private sealed class FakeBuilder(BuildOutcome outcome, BuildOutcome? packOutcome = null, TestOutcome? testOutcome = null) : IAppBuilder
    {
        public string? TestedFolder { get; private set; }

        public string? TestResults { get; private set; }

        public Task<TestOutcome> TestAsync(string appFolder, string resultsFolder, IReadOnlyDictionary<string, string>? environment = null,
            CancellationToken cancellationToken = default)
        {
            TestedFolder = appFolder;
            TestResults = resultsFolder;
            return Task.FromResult(testOutcome ?? new TestOutcome(["LegacyShop.sln"], null));
        }

        public string? PackedProject { get; private set; }

        public string? PackedProjectText { get; private set; }

        public string? PackedVersion { get; private set; }

        public string? PackOutput { get; private set; }

        public IReadOnlyDictionary<string, string>? PackEnvironment { get; private set; }

        public IReadOnlyDictionary<string, string>? BuildEnvironment { get; private set; }

        public string? Folder { get; private set; }

        public string? WebProject { get; private set; }

        public bool HadReadme { get; private set; }

        /// <summary>The repo's README at its repo path, two folders above the app.</summary>
        public string? RepoReadme { get; private set; }

        public Task<BuildOutcome> PackAsync(string project, string version, string output, IReadOnlyDictionary<string, string>? environment = null,
            CancellationToken cancellationToken = default)
        {
            PackedProject = project;
            PackedProjectText = File.ReadAllText(project);
            PackedVersion = version;
            PackOutput = output;
            PackEnvironment = environment;
            return Task.FromResult(packOutcome ?? new BuildOutcome(true, [], []));
        }

        public Task<BuildOutcome> BuildAsync(string appFolder, IReadOnlyDictionary<string, string>? environment = null, CancellationToken cancellationToken = default)
        {
            Folder = appFolder;
            BuildEnvironment = environment;
            var repoReadme = Path.Combine(appFolder, "..", "..", "README.md");
            RepoReadme = File.Exists(repoReadme) ? File.ReadAllText(repoReadme) : null;
            WebProject = File.ReadAllText(Path.Combine(appFolder, "LegacyShop.Web", "LegacyShop.Web.csproj"));
            HadReadme = File.Exists(Path.Combine(appFolder, "README.md"));
            return Task.FromResult(outcome);
        }
    }

    private static CorpusEntry Entry(string commit, string? path = AppPath, IReadOnlyList<string>? support = null) =>
        new("legacy-shop", "quelvo-corpus", commit, ["mvc5"], new ExpectedOutcome(true, true, true), path, support);

    private static CorpusEntry Ported(string commit) =>
        Entry(commit, support: ["README.md", "libs/feed"]) with { Ported = [new PortedPackage("Newtonsoft.Json", "14.0.0", "libs/Widget", "Widget.csproj", "libs/feed")] };

    private string Shared => Path.Combine(_root, "shared-packages");

    [Fact]
    public async Task A_ported_package_is_migrated_and_packed_into_its_feed_then_the_app_moves_to_it()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Ported(Commit), TestContext.Current.CancellationToken);

        result.FailureReason.ShouldBeNull();
        builder.PackedProject.ShouldNotBeNull().ShouldEndWith(Path.Combine("libs", "Widget", "Widget.csproj"));
        builder.PackedProjectText.ShouldNotBeNull().ShouldContain("Sdk=\"Microsoft.NET.Sdk\"");
        builder.PackedVersion.ShouldBe("14.0.0");
        builder.PackOutput.ShouldNotBeNull().ShouldStartWith(Work);
        builder.PackOutput.ShouldEndWith(Path.Combine("libs", "feed"));
        builder.WebProject.ShouldNotBeNull().ShouldContain("<PackageReference Include=\"Newtonsoft.Json\" Version=\"14.0.0\" />");

        // One packages folder of the run's own, for the pack and the build alike.
        var packages = builder.BuildEnvironment.ShouldNotBeNull()["NUGET_PACKAGES"];
        packages.ShouldStartWith(Work);
        builder.PackEnvironment.ShouldNotBeNull()["NUGET_PACKAGES"].ShouldBe(packages);
        builder.BuildEnvironment["RestoreAdditionalProjectFallbackFolders"].ShouldBe(Shared);
    }

    [Fact]
    public async Task A_ported_version_already_in_the_shared_packages_folder_fails_the_entry_without_packing()
    {
        var stale = Path.Combine(Shared, "newtonsoft.json", "14.0.0");
        Directory.CreateDirectory(stale);
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Ported(Commit), TestContext.Current.CancellationToken);

        builder.PackedProject.ShouldBeNull();
        builder.Folder.ShouldBeNull();
        result.FailureReason.ShouldNotBeNull().ShouldContain("already in the shared NuGet packages folder");
        result.FailureReason.ShouldEndWith("delete " + stale);
    }

    [Fact]
    public async Task A_ported_feed_that_is_not_a_support_path_fails_the_entry()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));
        var entry = Ported(Commit) with { Support = ["README.md"] };

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(entry, TestContext.Current.CancellationToken);

        builder.PackedProject.ShouldBeNull();
        result.FailureReason.ShouldBe("ported package Newtonsoft.Json's feed is not one of the entry's support paths: libs/feed");
    }

    [Fact]
    public async Task A_ported_package_that_does_not_pack_fails_the_entry_without_building()
    {
        var error = new BuildError("CS0246", "Widget.csproj", "Widget.cs", 3, "The type or namespace name 'IHttpModule' could not be found");
        var builder = new FakeBuilder(new BuildOutcome(true, [], []), new BuildOutcome(false, [], [error]));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Ported(Commit), TestContext.Current.CancellationToken);

        builder.Folder.ShouldBeNull();
        result.Built.ShouldBeFalse();
        result.FailureReason.ShouldBe("ported package Newtonsoft.Json 14.0.0 did not pack: 1 distinct error(s) (CS0246 x1)");
        result.BuildErrors.ShouldBe([error]);
    }

    [Fact]
    public async Task An_entry_without_ported_packages_builds_with_the_usual_packages_folder()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        await new CodemodBuildRunner(Clone, builder, Work).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        builder.BuildEnvironment.ShouldBeNull();
        builder.PackedProject.ShouldBeNull();
    }

    [Fact]
    public async Task Checks_out_support_paths_at_their_repo_paths_next_to_the_app()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        await new CodemodBuildRunner(Clone, builder, Work).RunAsync(Entry(Commit, support: ["README.md"]), TestContext.Current.CancellationToken);

        builder.RepoReadme.ShouldBe("synthetic corpus for a test\n");

        var without = new FakeBuilder(new BuildOutcome(true, [], []));
        await new CodemodBuildRunner(Clone, without, Work).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);
        without.RepoReadme.ShouldBeNull();
    }

    [Theory]
    [InlineData(AppPath, "../outside", "may not leave the repo")]
    [InlineData(AppPath, "apps\\nuget.config", "may not leave the repo")]
    [InlineData(null, "README.md", "support paths need an entry path")]
    public async Task A_support_path_it_cannot_use_fails_the_entry_without_building(string? path, string support, string reason)
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work).RunAsync(Entry(Commit, path, [support]), TestContext.Current.CancellationToken);

        builder.Folder.ShouldBeNull();
        result.FailureReason.ShouldNotBeNull().ShouldContain(reason);
    }

    [Fact]
    public async Task Checks_out_the_folder_at_the_commit_runs_the_codemods_then_builds()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        builder.Folder.ShouldNotBeNull();
        builder.Folder.ShouldStartWith(Work);
        builder.HadReadme.ShouldBeFalse(); // only the entry's folder, not the whole repo
        builder.WebProject.ShouldNotBeNull();
        builder.WebProject.ShouldContain("<Project Sdk=\"Microsoft.NET.Sdk.Web\">");
        builder.WebProject.ShouldContain("net10.0");

        result.Built.ShouldBeTrue();
        result.TestsPassed.ShouldBeFalse();
        result.ReplayClean.ShouldBeFalse();
        result.NotRun.ShouldBe(["tests", "replay"]);
        result.CostUsd.ShouldBe(0m);
        result.Steps.ShouldBeGreaterThan(1);
        result.FailureReason.ShouldBeNull();
        EvalHarness.Score(Entry(Commit).Expected, result).ShouldBeFalse(); // tests and replay not run never count as passed
    }

    [Fact]
    public async Task Leaves_the_clone_alone_and_deletes_its_work_folder()
    {
        var before = Git("status", "--porcelain");

        await new CodemodBuildRunner(Clone, new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], [])), Work)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        Git("status", "--porcelain").ShouldBe(before);
        File.ReadAllText(Path.Combine(Clone, AppPath, "LegacyShop.Web", "LegacyShop.Web.csproj"))
            .ShouldNotContain("Microsoft.NET.Sdk");
        Directory.EnumerateFileSystemEntries(Work).ShouldBeEmpty();
    }

    [Fact]
    public async Task Keeps_the_work_folder_when_asked()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []));

        await new CodemodBuildRunner(Clone, builder, Work, keepWork: true)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        Directory.Exists(builder.Folder).ShouldBeTrue();
    }

    [Fact]
    public async Task A_failed_build_carries_its_errors_and_names_the_codes()
    {
        BuildError[] errors =
        [
            new("CS0246", "LegacyShop.Web/LegacyShop.Web.csproj", "LegacyShop.Web/A.cs", 3, "type not found"),
            new("CS0246", "LegacyShop.Web/LegacyShop.Web.csproj", "LegacyShop.Web/B.cs", 4, "type not found"),
            new("SYSLIB0011", "LegacyShop.Domain/LegacyShop.Domain.csproj", "LegacyShop.Domain/Order.cs", 9, "obsolete"),
        ];

        var result = await new CodemodBuildRunner(Clone, new FakeBuilder(new BuildOutcome(false, ["LegacyShop.sln"], errors)), Work)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        result.Built.ShouldBeFalse();
        result.BuildErrors.ShouldBe(errors);
        result.FailureReason.ShouldBe("build failed: 3 distinct error(s) (CS0246 x2, SYSLIB0011 x1)");
    }

    [Fact]
    public async Task A_failed_build_with_no_error_lines_says_why()
    {
        var result = await new CodemodBuildRunner(Clone, new FakeBuilder(new BuildOutcome(false, [], [], "no .sln")), Work)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        result.FailureReason.ShouldBe("build failed: no .sln");
    }

    [Theory]
    [InlineData("abc123", "not a full 40-character SHA")]
    [InlineData("0000000000000000000000000000000000000000", "all-zero placeholder")]
    [InlineData("1111111111111111111111111111111111111111", "git archive")]
    public async Task A_commit_it_cannot_use_fails_the_entry_without_building(string commit, string reason)
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work).RunAsync(Entry(commit), TestContext.Current.CancellationToken);

        builder.Folder.ShouldBeNull();
        result.Built.ShouldBeFalse();
        result.NotRun.ShouldBe(["build", "tests", "replay"]);
        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain(reason);
        Directory.EnumerateFileSystemEntries(Work).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("apps/Missing", "git archive")]
    [InlineData("apps/../..", "may not leave the repo")]
    public async Task A_path_it_cannot_use_fails_the_entry_without_building(string path, string reason)
    {
        var builder = new FakeBuilder(new BuildOutcome(true, [], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work).RunAsync(Entry(Commit, path), TestContext.Current.CancellationToken);

        builder.Folder.ShouldBeNull();
        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain(reason);
    }

    [Fact]
    public async Task A_missing_clone_fails_the_entry()
    {
        var result = await new CodemodBuildRunner(Path.Combine(_root, "nope"), new FakeBuilder(new BuildOutcome(true, [], [])), Work)
            .RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain("corpus clone not found");
    }

    private string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Clone,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args))
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, $"git {string.Join(' ', args)}: {error}");
        return output;
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private static TestOutcome Ran(int executed, int failed, params string[] failedTests) =>
        new(["LegacyShop.sln"], new TestCounts(executed + 1, executed, executed - failed, failed, failedTests));

    [Fact]
    public async Task A_clean_build_is_tested_and_passing_tests_count()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []), testOutcome: Ran(4, 0));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        builder.TestedFolder.ShouldBe(builder.Folder);
        builder.TestResults.ShouldNotBeNull().ShouldStartWith(Work);
        result.TestsPassed.ShouldBeTrue();
        result.Tests.ShouldBe(Ran(4, 0).Counts);
        result.NotRun.ShouldBe(["replay"]);
        result.FailureReason.ShouldBeNull();
    }

    [Fact]
    public async Task Failed_tests_fail_the_check_and_are_named()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []), testOutcome: Ran(4, 2, "Prices_round", "Slots_fill"));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        result.TestsPassed.ShouldBeFalse();
        result.NotRun.ShouldBe(["replay"]);
        result.FailureReason.ShouldBe("tests: 2 of 4 failed (Prices_round, Slots_fill)");
    }

    [Fact]
    public async Task No_test_results_from_an_app_without_test_projects_leaves_tests_not_run_and_says_nothing()
    {
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        builder.TestedFolder.ShouldNotBeNull();
        result.TestsPassed.ShouldBeFalse();
        result.Tests.ShouldBeNull();
        result.NotRun.ShouldBe(["tests", "replay"]);
        result.FailureReason.ShouldBeNull();
    }

    [Fact]
    public async Task A_test_project_whose_tests_dotnet_test_cannot_run_is_reported()
    {
        // NUnit 2 has no adapter for dotnet test: it builds and exits 0 having run nothing.
        var project = Path.Combine(Clone, "apps", "LegacyShop", "LegacyShop.Tests", "LegacyShop.Tests.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"NUnit\" Version=\"2.6.4\" />\n  </ItemGroup>\n</Project>\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "tests");
        var builder = new FakeBuilder(new BuildOutcome(true, ["LegacyShop.sln"], []));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Entry(Git("rev-parse", "HEAD").Trim()), TestContext.Current.CancellationToken);

        result.TestsPassed.ShouldBeFalse();
        result.NotRun.ShouldBe(["tests", "replay"]);
        result.FailureReason.ShouldBe("tests: 1 test project(s), but dotnet test ran no tests (no test SDK or adapter it can run)");
    }

    [Fact]
    public async Task A_failed_build_is_not_tested()
    {
        var builder = new FakeBuilder(new BuildOutcome(false, ["LegacyShop.sln"], [new BuildError("CS0246", null, "A.cs", 1, "missing")]), testOutcome: Ran(4, 0));

        var result = await new CodemodBuildRunner(Clone, builder, Work, sharedPackages: Shared).RunAsync(Entry(Commit), TestContext.Current.CancellationToken);

        builder.TestedFolder.ShouldBeNull();
        result.Tests.ShouldBeNull();
        result.NotRun.ShouldBe(["tests", "replay"]);
    }
}

public class MigrationRootTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), $"quelvo-root-{Guid.NewGuid():N}");

    public MigrationRootTests() => Directory.CreateDirectory(_work);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private string App(string solution, string text)
    {
        var app = Path.Combine(_work, "Repo", "Solution");
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, solution), text);
        return app;
    }

    [Fact]
    public void Is_the_app_folder_when_every_project_is_inside_it()
    {
        var app = App("App.sln", "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Web\", \"Web\\Web.csproj\", \"{1}\"\nEndProject\n");

        CodemodBuildRunner.MigrationRoot(app, _work).ShouldBe(app);
    }

    [Fact]
    public void Widens_to_the_folder_holding_projects_the_solution_references_outside_it()
    {
        var app = App("App.sln",
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Web\", \"Web\\Web.csproj\", \"{1}\"\nEndProject\n"
            + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Contracts\", \"..\\tools\\Contracts\\Contracts.csproj\", \"{2}\"\nEndProject\n");

        CodemodBuildRunner.MigrationRoot(app, _work).ShouldBe(Path.Combine(_work, "Repo"));
    }

    [Fact]
    public void Reads_slnx_project_paths()
    {
        var app = App("App.slnx", "<Solution>\n  <Project Path=\"../shared/Lib/Lib.csproj\" />\n</Solution>\n");

        CodemodBuildRunner.MigrationRoot(app, _work).ShouldBe(Path.Combine(_work, "Repo"));
    }

    [Fact]
    public void Never_leaves_the_work_folder()
    {
        var app = App("App.sln", "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Far\", \"..\\..\\..\\elsewhere\\Far.csproj\", \"{1}\"\nEndProject\n");

        CodemodBuildRunner.MigrationRoot(app, _work).ShouldBe(app);
    }
}
