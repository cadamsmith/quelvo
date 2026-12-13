using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Cli.Tests;

/// <summary>The eval harness and <c>quelvo eval</c> with a fake runner. The report is covered in <see cref="ReportCommandTests"/>.</summary>
public class ReportAndEvalWiringTests
{
    private sealed class FakeRunner : IEvalRunner
    {
        public List<string> Ran { get; } = [];

        public Task<RunResult> RunAsync(CorpusEntry entry, CancellationToken cancellationToken = default)
        {
            Ran.Add(entry.Name);
            return Task.FromResult(new RunResult(entry.Name, Built: true, TestsPassed: true, ReplayClean: false, CostUsd: 1.5m, Steps: 3));
        }
    }

    [Fact]
    public async Task Eval_harness_loads_the_example_manifest_scores_runs_and_writes_results()
    {
        var manifest = CorpusManifest.Load(Path.Combine(RepoPaths.Manifests, "corpus.example.json"));
        manifest.Entries.Count.ShouldBe(2);
        manifest.Entries.ShouldAllBe(e => e.Commit.Length == 40);
        manifest.Entries[0].Path.ShouldBe("eShopModernizing/eShopLegacyMVCSolution");

        var resultsPath = Path.Combine(Path.GetTempPath(), $"quelvo-evals-{Guid.NewGuid():N}.json");
        try
        {
            var summary = await new EvalHarness(new FakeRunner())
                .RunAsync(manifest, resultsPath, TestContext.Current.CancellationToken);

            summary.Total.ShouldBe(2);
            summary.Passed.ShouldBe(1); // the entry expecting a clean replay fails; the other expects nothing
            summary.TotalCostUsd.ShouldBe(3.0m);
            File.ReadAllText(resultsPath).ShouldContain("\"metExpectations\": false");
        }
        finally
        {
            File.Delete(resultsPath);
        }
    }

    [Fact]
    public void The_real_manifest_pins_real_commits()
    {
        var manifest = CorpusManifest.Load(Path.Combine(RepoPaths.Manifests, "corpus.json"));

        manifest.Entries.ShouldNotBeEmpty();
        manifest.Entries.Select(e => e.Name).ShouldBeUnique();
        manifest.Entries.ShouldAllBe(e =>
            e.Commit.Length == 40 && e.Commit.All(char.IsAsciiHexDigitLower) && e.Commit.Any(c => c != '0'));
        manifest.Entries.ShouldAllBe(e => e.Repo == "quelvo-corpus");
    }

    [Fact]
    public void The_baseline_has_a_result_for_every_entry_of_the_real_manifest()
    {
        var manifest = CorpusManifest.Load(Path.Combine(RepoPaths.Manifests, "corpus.json"));
        var baseline = EvalRunSummary.Load(Path.Combine(RepoPaths.Manifests, "..", "baselines", "corpus.json"));

        baseline.Scores.Select(s => s.Name).ShouldBe(manifest.Entries.Select(e => e.Name));
        baseline.Scores.SelectMany(s => s.Result.BuildErrors).ShouldAllBe(e => e.File == null || !Path.IsPathRooted(e.File));
    }

    [Fact]
    public async Task Eval_command_runs_one_entry_prints_a_table_and_fails_when_expectations_are_not_met()
    {
        var runner = new FakeRunner();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await EvalCommand.RunAsync(
            Path.Combine(RepoPaths.Manifests, "corpus.example.json"), RepoPaths.Root, "dasblog", null,
            _ => runner, output, error, TestContext.Current.CancellationToken);

        runner.Ran.ShouldBe(["dasblog"]);
        exitCode.ShouldBe(0); // dasblog expects nothing, so it meets expectations
        output.ToString().ShouldContain("1 of 1 met expectations");
        output.ToString().ShouldContain("dasblog");

        exitCode = await EvalCommand.RunAsync(
            Path.Combine(RepoPaths.Manifests, "corpus.example.json"), RepoPaths.Root, null, null,
            _ => new FakeRunner(), output, error, TestContext.Current.CancellationToken);
        exitCode.ShouldBe(1);
    }

    [Fact]
    public async Task With_a_baseline_the_eval_command_fails_only_on_a_regression()
    {
        var manifest = Path.Combine(RepoPaths.Manifests, "corpus.example.json");
        var baseline = Path.Combine(Path.GetTempPath(), $"quelvo-baseline-{Guid.NewGuid():N}.json");
        try
        {
            await new EvalHarness(new FakeRunner()).RunAsync(CorpusManifest.Load(manifest), baseline, TestContext.Current.CancellationToken);
            using var output = new StringWriter();
            using var error = new StringWriter();

            // Same results: one entry misses its target, but nothing regressed.
            var exitCode = await EvalCommand.RunAsync(
                manifest, RepoPaths.Root, null, null, _ => new FakeRunner(), output, error, TestContext.Current.CancellationToken, baseline);
            exitCode.ShouldBe(0);
            output.ToString().ShouldContain("0 regression(s), 0 better, 0 new.");

            exitCode = await EvalCommand.RunAsync(
                manifest, RepoPaths.Root, null, null, _ => new BrokenRunner(), output, error, TestContext.Current.CancellationToken, baseline);
            exitCode.ShouldBe(1);
            output.ToString().ShouldContain("dasblog: regressed: got to compile, was passing tests");
            output.ToString().ShouldContain("    + CS0246 Global.asax.cs: The type or namespace name 'HttpApplication' could not be found");
        }
        finally
        {
            File.Delete(baseline);
        }
    }

    [Fact]
    public async Task Eval_command_rejects_a_baseline_it_cannot_read()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await EvalCommand.RunAsync(
            Path.Combine(RepoPaths.Manifests, "corpus.example.json"), RepoPaths.Root, null, null,
            _ => new FakeRunner(), output, error, TestContext.Current.CancellationToken, Path.Combine(RepoPaths.Root, "no-such-baseline.json"));

        exitCode.ShouldBe(1);
        error.ToString().ShouldStartWith("Could not read baseline");
    }

    private sealed class BrokenRunner : IEvalRunner
    {
        public Task<RunResult> RunAsync(CorpusEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RunResult(entry.Name, Built: false, TestsPassed: false, ReplayClean: false, CostUsd: 0m, Steps: 3)
            {
                BuildErrors = [new BuildError("CS0246", "App.csproj", "Global.asax.cs", 4, "The type or namespace name 'HttpApplication' could not be found")],
            });
    }

    [Fact]
    public async Task Eval_command_names_the_entries_when_asked_for_one_that_is_not_there()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await EvalCommand.RunAsync(
            Path.Combine(RepoPaths.Manifests, "corpus.example.json"), RepoPaths.Root, "nope", null,
            _ => new FakeRunner(), output, error, TestContext.Current.CancellationToken);

        exitCode.ShouldBe(1);
        error.ToString().ShouldContain("Entries: eshop-modernizing-mvc, dasblog");
    }
}
