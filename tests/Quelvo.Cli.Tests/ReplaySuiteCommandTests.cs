using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Quelvo.Evals;
using Quelvo.Recording;
using Quelvo.Replay;

namespace Quelvo.Cli.Tests;

public sealed class ReplaySuiteCommandTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "quelvo-replay-suite-" + Guid.NewGuid().ToString("N"));

    public ReplaySuiteCommandTests() => Directory.CreateDirectory(Recording);

    private string Recording => Path.Combine(root, "recordings", "smoke");

    private string Expected => Path.Combine(root, "expected", "smoke.json");

    private string Suite => Path.Combine(root, "suite");

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private void Record(string id, string path, int minute)
    {
        var exchange = new RecordedExchange
        {
            Id = id,
            StartedAt = new DateTimeOffset(2026, 11, 26, 12, minute, 0, TimeSpan.Zero),
            Request = { Method = "GET", PathAndQuery = path },
        };
        File.WriteAllText(
            Path.Combine(Recording, id + ".json"),
            JsonSerializer.Serialize(exchange, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Records two requests and saves a synthetic legacy app's pass of them.</summary>
    private void SaveLegacyPass()
    {
        Record("a", "/", 0);
        Record("b", "/Catalog?page=2", 1);
        using var legacy = new ReplayCommandTests.FakeApp(path => (200, "<p>page " + path + "</p>"));
        var (exitCode, _, error) = Run("replay", Recording, "--legacy", legacy.BaseUrl, "--save-expected", Expected);
        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
    }

    [Fact]
    public void Writes_the_project_and_lists_the_test_with_paths_relative_to_the_suite()
    {
        SaveLegacyPass();

        var (exitCode, output, error) = Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected, "--migrated-db-env", "SHOP_DB");

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain($"Added test 'smoke' in {Suite} (1 test(s)).");
        output.ShouldContain("set SHOP_DB");
        foreach (var file in new[] { "ReplaySuite.csproj", "ReplaySuiteTests.cs", "Directory.Build.props", "Directory.Packages.props", "global.json", ".gitignore", "README.md", Path.Combine(".config", "dotnet-tools.json") })
        {
            File.Exists(Path.Combine(Suite, file)).ShouldBeTrue(file);
        }

        var entry = ReplaySuite.LoadManifest(Path.Combine(Suite, "suite.json")).Entries.ShouldHaveSingleItem();
        entry.Name.ShouldBe("smoke");
        entry.Recording.ShouldBe("../recordings/smoke");
        entry.Expected.ShouldBe("../expected/smoke.json");
        entry.MigratedDbEnv.ShouldBe(["SHOP_DB"]);
        File.ReadAllText(Path.Combine(Suite, ".config", "dotnet-tools.json")).ShouldContain("\"quelvo.cli\"");
        File.ReadAllText(Path.Combine(Suite, "README.md")).ShouldContain("Seed the migrated app's databases");
    }

    [Fact]
    public void Emitting_the_same_test_twice_equals_emitting_it_once_and_another_name_adds_a_test()
    {
        SaveLegacyPass();
        Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected).ExitCode.ShouldBe(0);
        var first = Snapshot();

        var (exitCode, output, _) = Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected);

        exitCode.ShouldBe(0);
        output.ShouldContain("Replaced test 'smoke'");
        Snapshot().ShouldBe(first);

        Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected, "--name", "smoke-again").ExitCode.ShouldBe(0);
        ReplaySuite.LoadManifest(Path.Combine(Suite, "suite.json")).Entries.Select(e => e.Name).ShouldBe(["smoke", "smoke-again"]);
    }

    private Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(Suite, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(Suite, f), File.ReadAllText);

    [Fact]
    public void A_connection_string_in_place_of_a_variable_name_is_refused_and_nothing_is_written()
    {
        SaveLegacyPass();

        var (exitCode, _, error) = Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected,
            "--migrated-db-env", "Server=.;Database=Shop");

        exitCode.ShouldBe(1);
        error.ShouldContain("never the connection string");
        Directory.Exists(Suite).ShouldBeFalse();
    }

    [Fact]
    public void A_missing_recording_a_pass_in_the_recording_folder_or_a_bad_name_is_refused()
    {
        SaveLegacyPass();
        var inRecording = Path.Combine(Recording, "pass.json");
        File.Copy(Expected, inRecording);
        try
        {
            Run("replay-suite", Suite, "--recording", Recording, "--expected", inRecording).Error.ShouldContain("move it out");
        }
        finally
        {
            File.Delete(inRecording);
        }

        Run("replay-suite", Suite, "--recording", Path.Combine(root, "nope"), "--expected", Expected).Error.ShouldContain("Recording folder not found");
        Run("replay-suite", Suite, "--recording", Recording, "--expected", Path.Combine(root, "nope.json")).ExitCode.ShouldBe(1);
        Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected, "--name", "two words").Error.ShouldContain("can't name a test");
        Directory.Exists(Suite).ShouldBeFalse();
    }

    [Fact]
    public void The_generated_project_pins_the_xunit_version_this_repository_uses()
    {
        var props = XDocument.Load(Path.Combine(RepoPaths.Root, "Directory.Packages.props"));
        var xunit = props.Descendants("PackageVersion").Single(e => (string?)e.Attribute("Include") == "xunit.v3");
        ((string?)xunit.Attribute("Version")).ShouldBe(ReplaySuite.XunitVersion);
    }

    [Fact]
    public async Task The_suite_runs_with_dotnet_test_passes_on_a_matching_app_and_fails_with_the_diff_on_a_changed_one()
    {
        SaveLegacyPass();
        Run("replay-suite", Suite, "--recording", Recording, "--expected", Expected).ExitCode.ShouldBe(0);
        var changed = false;
        using var migrated = new ReplayCommandTests.FakeApp(path =>
            (200, changed && path.StartsWith("/Catalog", StringComparison.Ordinal) ? "<p>no products</p>" : "<p>page " + path + "</p>"));

        var (cleanExit, cleanOutput) = await DotnetTestAsync(migrated.BaseUrl, build: true);

        cleanExit.ShouldBe(0, cleanOutput);
        cleanOutput.ShouldContain("succeeded: 1");
        File.Exists(Path.Combine(Suite, "results", "smoke.json")).ShouldBeTrue();

        changed = true;
        var (failExit, failOutput) = await DotnetTestAsync(migrated.BaseUrl, build: false);

        failExit.ShouldNotBe(0);
        failOutput.ShouldContain("The migrated app differs from the saved legacy pass.");
        failOutput.ShouldContain("/Catalog?page=2");
    }

    [Fact]
    public async Task The_tests_run_one_at_a_time_in_suite_order()
    {
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        foreach (var name in new[] { "zulu", "mike", "alpha" })
        {
            var recording = Path.Combine(root, "recordings", name);
            Directory.CreateDirectory(recording);
            foreach (var (id, minute) in new[] { ("1", 0), ("2", 1) })
            {
                var exchange = new RecordedExchange
                {
                    Id = name + id,
                    StartedAt = new DateTimeOffset(2026, 11, 26, 12, minute, 0, TimeSpan.Zero),
                    Request = { Method = "GET", PathAndQuery = $"/{name}/{id}" },
                };
                File.WriteAllText(Path.Combine(recording, exchange.Id + ".json"), JsonSerializer.Serialize(exchange, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }

            var expected = Path.Combine(root, "expected", name + ".json");
            using (var legacy = new ReplayCommandTests.FakeApp(path => (200, "<p>" + path + "</p>")))
            {
                Run("replay", recording, "--legacy", legacy.BaseUrl, "--save-expected", expected).ExitCode.ShouldBe(0);
            }

            Run("replay-suite", Suite, "--recording", recording, "--expected", expected).ExitCode.ShouldBe(0);
        }

        using var migrated = new ReplayCommandTests.FakeApp(path =>
        {
            requests.Enqueue(path);
            return (200, "<p>" + path + "</p>");
        });

        var (exitCode, output) = await DotnetTestAsync(migrated.BaseUrl, build: true);

        exitCode.ShouldBe(0, output);
        output.ShouldContain("succeeded: 3");
        requests.ShouldBe(["/zulu/1", "/zulu/2", "/mike/1", "/mike/2", "/alpha/1", "/alpha/2"]);
    }

    private async Task<(int ExitCode, string Output)> DotnetTestAsync(string migratedUrl, bool build)
    {
        var dotnet = DotnetBuilder.DotnetHost(Environment.ProcessPath, Environment.GetEnvironmentVariable,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant());
        var start = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = Suite,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("test");
        if (!build)
        {
            start.ArgumentList.Add("--no-build");
        }

        start.Environment[ReplaySuite.MigratedUrlVariable] = migratedUrl;
        start.Environment[ReplaySuite.CommandVariable] = Path.Combine(AppContext.BaseDirectory, "quelvo.dll");
        if (Path.IsPathRooted(dotnet))
        {
            start.Environment["DOTNET_HOST_PATH"] = dotnet;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await error);
    }
}
