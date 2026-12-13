using System.Xml.Linq;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>Sums the counters and failed tests of TRX files, the results <c>dotnet test --logger trx</c> writes (ADR 0147).</summary>
public static class TrxReader
{
    private static readonly string[] FailedOutcomes = ["Failed", "Error", "Timeout", "Aborted"];

    /// <summary>The summed counts, or null when there is no TRX file: then no test ran.</summary>
    public static TestCounts? Read(IEnumerable<string> trxTexts)
    {
        TestCounts? sum = null;
        foreach (var text in trxTexts)
        {
            var document = XDocument.Parse(text);
            var counters = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Counters");
            int Count(string name) => int.TryParse(counters?.Attribute(name)?.Value, out var n) ? n : 0;
            var failedTests = document.Descendants()
                .Where(e => e.Name.LocalName == "UnitTestResult" && FailedOutcomes.Contains(e.Attribute("outcome")?.Value, StringComparer.Ordinal))
                .Select(e => e.Attribute("testName")?.Value ?? "?")
                .ToList();
            var failed = Math.Max(Count("failed") + Count("error") + Count("timeout") + Count("aborted"), failedTests.Count);
            sum = new TestCounts(
                (sum?.Total ?? 0) + Count("total"),
                (sum?.Executed ?? 0) + Count("executed"),
                (sum?.Passed ?? 0) + Count("passed"),
                (sum?.Failed ?? 0) + failed,
                [.. sum?.FailedTests ?? [], .. failedTests]);
        }

        return sum;
    }
}
