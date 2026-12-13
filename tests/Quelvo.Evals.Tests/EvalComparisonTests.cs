using Quelvo.Core;

namespace Quelvo.Evals.Tests;

public class EvalComparisonTests
{
    private static BuildError Error(string code, string file = "A.cs", int line = 1, string message = "m") =>
        new(code, "App.csproj", file, line, message);

    private static RunResult Result(string name, bool built = false, params BuildError[] errors) =>
        new(name, built, TestsPassed: false, ReplayClean: false, CostUsd: 0m, Steps: 1) { NotRun = ["tests", "replay"], BuildErrors = errors };

    private static RunResult SetupFailed(string name) =>
        new(name, Built: false, TestsPassed: false, ReplayClean: false, CostUsd: 0m, Steps: 0, FailureReason: "no clone") { NotRun = ["build", "tests", "replay"] };

    private static EvalRunSummary Run(params RunResult[] results) =>
        new(results.Length, 0, 0m, [.. results.Select(r => new EvalScore(r.Name, false, r))]);

    private static EntryComparison Single(RunResult before, RunResult after) =>
        EvalComparison.Compare(Run(before), Run(after)).ShouldHaveSingleItem();

    [Fact]
    public void Stage_is_how_far_the_run_got()
    {
        EvalComparison.Stage(SetupFailed("a")).ShouldBe(RunStage.Setup);
        EvalComparison.Stage(Result("a", false, Error("NU1101"), Error("CS0246"))).ShouldBe(RunStage.Restore);
        EvalComparison.Stage(Result("a", false, Error("CS0246"))).ShouldBe(RunStage.Compile);
        EvalComparison.Stage(Result("a", true)).ShouldBe(RunStage.Built);
    }

    [Fact]
    public void More_compile_errors_at_the_same_stage_are_not_a_regression()
    {
        // Fixing a using shows the errors it hid: progress, though the count goes up.
        var comparison = Single(Result("a", false, Error("CS0234")), Result("a", false, Error("CS0117", "B.cs"), Error("CS0122", "C.cs")));

        comparison.Change.ShouldBe(EntryChange.Same);
        comparison.Reasons.ShouldBeEmpty();
        comparison.GoneErrors.ShouldBe([new ErrorKey("CS0234", "A.cs", "m")]);
        comparison.NewErrors.Count.ShouldBe(2);
    }

    [Fact]
    public void Getting_past_restore_with_many_compile_errors_is_better()
    {
        Single(Result("a", false, Error("NU1101")), Result("a", false, Error("CS0246"), Error("CS0234", "B.cs"))).Change.ShouldBe(EntryChange.Better);
    }

    [Fact]
    public void Fewer_errors_and_none_new_is_better()
    {
        Single(Result("a", false, Error("CS0234"), Error("CS0246", "B.cs")), Result("a", false, Error("CS0234"))).Change.ShouldBe(EntryChange.Better);
    }

    [Fact]
    public void A_moved_line_is_the_same_error()
    {
        var comparison = Single(Result("a", false, Error("CS0234", line: 3)), Result("a", false, Error("CS0234", line: 9)));

        comparison.Change.ShouldBe(EntryChange.Same);
        comparison.NewErrors.ShouldBeEmpty();
        comparison.GoneErrors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("built", "compile", "got to compile, was a clean build")]
    [InlineData("compile", "restore", "got to restore, was compile")]
    [InlineData("compile", "setup", "got to setup, was compile")]
    public void Getting_less_far_is_a_regression(string before, string after, string reason)
    {
        static RunResult At(string stage) => stage switch
        {
            "built" => Result("a", true),
            "compile" => Result("a", false, Error("CS0246")),
            "restore" => Result("a", false, Error("NU1101")),
            _ => SetupFailed("a"),
        };

        var comparison = Single(At(before), At(after));

        comparison.Change.ShouldBe(EntryChange.Regressed);
        comparison.Reasons.ShouldBe([reason]);
    }

    [Fact]
    public void New_codemod_failures_and_unwritten_files_are_regressions()
    {
        var comparison = Single(Result("a", false, Error("CS0246")), Result("a", false, Error("CS0246")) with { CodemodFailures = 1, UnwrittenFiles = 2 });

        comparison.Change.ShouldBe(EntryChange.Regressed);
        comparison.Reasons.ShouldBe(["1 codemod failure(s), was 0", "2 file(s) not written, was 0"]);
    }

    [Fact]
    public void An_entry_missing_from_the_run_is_a_regression_and_a_new_one_is_new()
    {
        var comparisons = EvalComparison.Compare(Run(Result("old")), Run(Result("fresh")));

        comparisons.Select(c => (c.Name, c.Change)).ShouldBe([("fresh", EntryChange.New), ("old", EntryChange.Missing)]);
    }

    [Fact]
    public void Groups_errors_by_code_and_message_across_entries()
    {
        var run = Run(
            Result("a", false, Error("CS0246", "A.cs", 1, "HttpApplication"), Error("CS0246", "B.cs", 2, "HttpApplication")),
            Result("b", false, Error("CS0246", "Global.asax.cs", 7, "HttpApplication"), Error("CS0234", message: "Optimization")),
            Result("c", false, Error("CS0234", message: "Optimization")),
            Result("d", false, Error("CS0103", message: "only here")));

        var groups = EvalComparison.Groups(run);

        groups.Select(g => (g.Code, g.Message, g.Entries.Count, g.Occurrences)).ShouldBe([
            ("CS0246", "HttpApplication", 2, 3),
            ("CS0234", "Optimization", 2, 2),
            ("CS0103", "only here", 1, 1),
        ]);
    }

    private static RunResult Tested(string name, int executed, int failed) =>
        Result(name, true) with { TestsPassed = executed > 0 && failed == 0, NotRun = ["replay"], Tests = new TestCounts(executed, executed, executed - failed, failed, [.. Enumerable.Range(1, failed).Select(i => $"T{i}")]) };

    [Fact]
    public void Passing_tests_are_a_stage_above_a_clean_build()
    {
        EvalComparison.Stage(Tested("a", 3, 0)).ShouldBe(RunStage.TestsPassed);
        EvalComparison.Stage(Tested("a", 3, 1)).ShouldBe(RunStage.Built);
        Single(Result("a", true), Tested("a", 3, 0)).Change.ShouldBe(EntryChange.Better);
    }

    [Fact]
    public void Tests_that_stop_passing_are_a_regression()
    {
        var comparison = Single(Tested("a", 3, 0), Tested("a", 3, 1));

        comparison.Change.ShouldBe(EntryChange.Regressed);
        comparison.Reasons.ShouldBe(["got to a clean build, was passing tests", "1 failed test(s), was 0"]);
    }

    [Fact]
    public void More_failed_tests_are_a_regression_and_fewer_are_not()
    {
        Single(Tested("a", 5, 1), Tested("a", 5, 2)).Reasons.ShouldBe(["2 failed test(s), was 1"]);
        Single(Tested("a", 5, 2), Tested("a", 5, 1)).Change.ShouldBe(EntryChange.Same);
    }

    [Fact]
    public void Tests_that_run_for_the_first_time_are_better_even_when_some_fail()
    {
        // Bonobo Git Server: its test project built for the first time, and 270 of 327 tests failed.
        Single(Result("a", false, Error("CS0246")), Tested("a", 327, 270)).Change.ShouldBe(EntryChange.Better);
        Single(Result("a", true), Tested("a", 327, 270)).Change.ShouldBe(EntryChange.Same);
    }

    [Fact]
    public void Tests_that_no_longer_run_after_a_clean_build_are_a_regression()
    {
        var comparison = Single(Tested("a", 3, 1), Result("a", true));

        comparison.Change.ShouldBe(EntryChange.Regressed);
        comparison.Reasons.ShouldBe(["no tests ran, 3 did before"]);
    }
}
