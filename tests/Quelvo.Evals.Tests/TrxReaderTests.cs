using Quelvo.Core;

namespace Quelvo.Evals.Tests;

/// <summary>Reading <c>dotnet test --logger trx</c> results (ADR 0147). The shape follows what .NET SDK 10.0.405 wrote.</summary>
public class TrxReaderTests
{
    private static string Trx(string counters, params (string Name, string Outcome)[] results) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun id="1" name="run" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
        {string.Concat(results.Select(r => $"    <UnitTestResult testId=\"x\" testName=\"{r.Name}\" outcome=\"{r.Outcome}\" />\n"))}  </Results>
          <ResultSummary outcome="Failed">
            <Counters {counters} />
          </ResultSummary>
        </TestRun>
        """;

    [Fact]
    public void No_trx_file_means_no_test_ran()
    {
        TrxReader.Read([]).ShouldBeNull();
    }

    [Fact]
    public void Counts_and_failed_tests_are_read()
    {
        var trx = Trx("""total="3" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" notExecuted="0" """,
            ("Skipped", "NotExecuted"), ("Passes", "Passed"), ("Fails", "Failed"));

        var counts = TrxReader.Read([trx]).ShouldNotBeNull();

        counts.ShouldBe(new TestCounts(3, 2, 1, 1, counts.FailedTests));
        counts.FailedTests.ShouldBe(["Fails"]);
    }

    [Fact]
    public void Errors_timeouts_and_aborts_count_as_failed()
    {
        var trx = Trx("""total="4" executed="4" passed="1" failed="0" error="1" timeout="1" aborted="1" """,
            ("A", "Passed"), ("B", "Error"), ("C", "Timeout"), ("D", "Aborted"));

        var counts = TrxReader.Read([trx]).ShouldNotBeNull();

        counts.Failed.ShouldBe(3);
        counts.FailedTests.ShouldBe(["B", "C", "D"]);
    }

    [Fact]
    public void Several_files_are_summed_in_order()
    {
        var first = Trx("""total="2" executed="2" passed="1" failed="1" """, ("A", "Passed"), ("B", "Failed"));
        var second = Trx("""total="5" executed="4" passed="3" failed="1" """, ("C", "Failed"));

        var counts = TrxReader.Read([first, second]).ShouldNotBeNull();

        counts.ShouldBe(new TestCounts(7, 6, 4, 2, counts.FailedTests));
        counts.FailedTests.ShouldBe(["B", "C"]);
    }

    [Fact]
    public void A_trx_with_no_tests_ran_counts_zero()
    {
        TrxReader.Read([Trx("""total="0" executed="0" passed="0" failed="0" """)]).ShouldBe(new TestCounts(0, 0, 0, 0, []), TestCountsComparer.Instance);
    }

    private sealed class TestCountsComparer : IEqualityComparer<TestCounts?>
    {
        public static TestCountsComparer Instance { get; } = new();

        public bool Equals(TestCounts? x, TestCounts? y) =>
            x is not null && y is not null && (x.Total, x.Executed, x.Passed, x.Failed) == (y.Total, y.Executed, y.Passed, y.Failed)
            && x.FailedTests.SequenceEqual(y.FailedTests);

        public int GetHashCode(TestCounts? obj) => obj?.Total ?? 0;
    }
}
