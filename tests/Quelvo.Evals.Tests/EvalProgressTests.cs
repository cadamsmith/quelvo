using Quelvo.Core;

namespace Quelvo.Evals.Tests;

/// <summary>The progress file the site's /evals page draws (ADR 0223).</summary>
public sealed class EvalProgressTests
{
    private static EvalScore Score(string name, bool built, bool tests = false, params string[] codes) => new(name, built && tests,
        new RunResult(name, built, tests, false, 0m, 3) { BuildErrors = [.. codes.Select((c, i) => new BuildError(c, "App.csproj", $"F{i}.cs", 1, $"{c} message"))] });

    private static EvalRunSummary Summary(params EvalScore[] scores) => new(scores.Length, scores.Count(s => s.MetExpectations), 0m, scores);

    private static CorpusManifest Manifest(params string[] names) =>
        new(null, [.. names.Select(n => new CorpusEntry(n, "quelvo-corpus", new string('0', 40), ["mvc5"], new ExpectedOutcome(true, false, false)))]);

    private static readonly DateTimeOffset Day = new(2026, 12, 13, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_cell_holds_the_stage_the_errors_and_whether_it_met_expectations()
    {
        var point = EvalProgress.Point(Summary(Score("a", false, false, "CS0246", "CS0246"), Score("b", true, true)), Day, "abcdef0123", "nightly");

        point.Date.ShouldBe("2026-12-13T05:00:00Z");
        point.Commit.ShouldBe("abcdef0123");
        point.Cells["a"].ShouldBe(new ProgressCell((int)EvalComparison.Stage(Score("a", false, false, "CS0246").Result), 2, false, null));
        point.Cells["b"].S.ShouldBe(4);
        point.Cells["b"].M.ShouldBeTrue();
    }

    [Fact]
    public void An_import_keeps_only_the_manifests_entries_sorts_by_date_and_drops_runs_that_changed_nothing()
    {
        var first = EvalProgress.Point(Summary(Score("a", false, false, "CS1"), Score("gone", true)), Day, null, "archive");
        var same = EvalProgress.Point(Summary(Score("a", false, false, "CS1"), Score("gone", false, false, "CS9")), Day.AddHours(1), null, "archive");
        var better = EvalProgress.Point(Summary(Score("a", true), Score("b", true)), Day.AddHours(2), "1234567", "nightly");
        var onlyGone = EvalProgress.Point(Summary(Score("gone", true)), Day.AddMinutes(30), null, "archive");

        var merged = EvalProgress.Merge(null, Manifest("a", "b"), [better, same, first, onlyGone], keepOtherEntries: false);

        merged.Entries.Select(e => e.Name).ShouldBe(["a", "b"]);
        merged.Stages.Count.ShouldBe(5);
        merged.Points.Select(p => p.Date).ShouldBe([first.Date, better.Date]);
        merged.Points[0].Cells.Keys.ShouldBe(["a"]);
        merged.Points[1].Cells.Keys.ShouldBe(["a", "b"], ignoreOrder: true);
    }

    [Fact]
    public void A_nightly_run_that_changed_nothing_adds_no_point_but_moves_the_last_run()
    {
        var first = EvalProgress.Point(Summary(Score("a", true)), Day, "1111111", "nightly");
        var history = EvalProgress.Merge(null, Manifest("a"), [first]);
        var again = EvalProgress.Point(Summary(Score("a", true)), Day.AddDays(1), "2222222", "nightly");

        var merged = EvalProgress.Merge(history, Manifest("a"), [again]);

        merged.Points.Count.ShouldBe(1);
        merged.LastRun.ShouldBe(new ProgressRun(again.Date, "2222222", "nightly"));
    }

    [Fact]
    public void A_nightly_merge_keeps_the_cells_of_entries_no_longer_in_the_manifest()
    {
        var old = EvalProgress.Point(Summary(Score("a", false, false, "CS1"), Score("renamed", true)), Day, null, "archive");

        var merged = EvalProgress.Merge(null, Manifest("a"), [old]);

        merged.Points[0].Cells.Keys.ShouldBe(["a", "renamed"], ignoreOrder: true);
        merged.Entries.Select(e => e.Name).ShouldBe(["a"]);
    }

    [Fact]
    public void Adding_to_an_existing_file_round_trips_through_json()
    {
        var path = Path.Combine(Path.GetTempPath(), $"quelvo-progress-{Guid.NewGuid():N}.json");
        try
        {
            var start = EvalProgress.Merge(null, Manifest("a"), [EvalProgress.Point(Summary(Score("a", false, false, "CS1")), Day, null, "archive")]);
            File.WriteAllText(path, start.ToJson());

            var loaded = EvalProgressFile.LoadOrNull(path).ShouldNotBeNull();
            var next = EvalProgress.Merge(loaded, Manifest("a"), [EvalProgress.Point(Summary(Score("a", true)), Day.AddDays(1), "1234567", "nightly")]);

            next.Points.Count.ShouldBe(2);
            next.Points[^1].Source.ShouldBe("nightly");
            EvalProgressFile.LoadOrNull(path + ".missing").ShouldBeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
