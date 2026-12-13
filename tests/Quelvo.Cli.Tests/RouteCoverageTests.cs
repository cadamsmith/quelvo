using Quelvo.Core;
using Quelvo.Replay;
using Quelvo.Report;

namespace Quelvo.Cli.Tests;

public sealed class RouteCoverageTests
{
    private static ActionInfo Mvc(string controller, string action, string[]? verbs = null, string[]? roles = null, string? route = null) =>
        new("Shop.csproj", controller, action, false, verbs ?? [], route, roles ?? [], roles is { Length: > 0 });

    private static ActionInfo Api(string controller, string action, string verb, string? route = null) =>
        new("Shop.csproj", controller, action, true, [verb], route, [], false);

    private static ReplayedExchange Exchange(string method, string path)
    {
        var response = new ResponseSnapshot(200, new Dictionary<string, string>(), "x");
        return new ReplayedExchange(method + path, method, path, response, response, [], []);
    }

    private static readonly ActionInfo[] Actions =
    [
        Mvc("Home", "Index"),
        Mvc("Catalog", "Edit", ["GET"], ["Admin"]),
        Mvc("Catalog", "Edit", ["POST"], ["Admin"]),
        Mvc("Orders", "Index"),
        Api("Items", "Get", "GET", "api/items/{id}"),
        Api("Posts", "GetAll", "GET"),
    ];

    [Theory]
    [InlineData("GET", "/", 0)]
    [InlineData("GET", "/Home", 0)]
    [InlineData("get", "/catalog/edit/13?x=1", 1)]
    [InlineData("POST", "/Catalog/Edit/13", 2)]
    [InlineData("GET", "/Orders", 3)]
    [InlineData("GET", "/api/items/7", 4)]
    [InlineData("GET", "/api/posts", 5)]
    [InlineData("DELETE", "/api/posts/2", -1)]
    [InlineData("GET", "/Catalog/Missing", -1)]
    [InlineData("GET", "/api/items", -1)]
    public void Matches_a_request_to_the_action_that_serves_it(string method, string path, int expected) =>
        RouteCoverage.Match(Actions, method, path).ShouldBe(expected);

    [Fact]
    public void Counts_requests_per_action_and_keeps_unmatched_ones()
    {
        var coverage = RouteCoverage.Compute(Actions, [Exchange("GET", "/"), Exchange("GET", "/"), Exchange("GET", "/nope")]);

        coverage.MatchedRequests.ShouldBe(2);
        coverage.Actions[0].Requests.ShouldBe(2);
        coverage.Actions.Count(c => c.Requests == 0).ShouldBe(5);
        coverage.Unmatched.Single().PathAndQuery.ShouldBe("/nope");
    }

    [Fact]
    public void The_report_lists_reached_and_missed_actions_and_roles()
    {
        var replay = new ReplayResult([Exchange("GET", "/Catalog/Edit/1"), Exchange("GET", "/")], [], []);
        var scan = new ScanResult(new Inventory("x", [], []), []) { Actions = Actions };

        var md = new MarkdownReportGenerator().Generate(new ConfidenceReport("Shop", new DateOnly(2026, 12, 6), replay) { Scan = scan });

        md.ShouldContain("## Route coverage");
        md.ShouldContain("| Actions in the source | 6 |");
        md.ShouldContain("| Actions reached by a replayed request | 2 |");
        md.ShouldContain("| Replayed requests matched to an action | 2 of 2 |");
        md.ShouldContain("| role Admin | 2 | 1 | 1 |");
        md.ShouldContain("- `Catalog`: `Edit (Admin)`");
        md.ShouldContain("- `Orders`: `Index`");
    }

    [Fact]
    public void The_report_lists_what_is_not_migrated_by_design_in_both_formats()
    {
        var replay = new ReplayResult([Exchange("GET", "/")], [], []);
        var dynamicData = new Finding("QV3008", Severity.High, "ASP.NET Dynamic Data → not migrated", "x", "Shop.csproj", "Shop/Admin/PageTemplates/List.aspx", 9);
        var other = new Finding("QV3003", Severity.High, "Web Forms pages → rewrite as Razor Pages", "x", "Shop.csproj", "Shop/Default.aspx");
        var report = new ConfidenceReport("Shop", new DateOnly(2026, 12, 13), replay) { Scan = new ScanResult(new Inventory("x", [], []), [dynamicData, other]) };

        var md = new MarkdownReportGenerator().Generate(report);
        var html = new HtmlReportGenerator().Generate(report);

        md.ShouldContain("- Not migrated by design: ASP.NET Dynamic Data, at Shop/Admin/PageTemplates/List.aspx.");
        md.ShouldNotContain("Not migrated by design: Web Forms");
        html.ShouldContain("Not migrated by design: ASP.NET Dynamic Data");
    }

    [Fact]
    public void The_report_says_coverage_was_not_measured_without_a_scan()
    {
        var md = new MarkdownReportGenerator().Generate(
            new ConfidenceReport("Shop", new DateOnly(2026, 12, 6), new ReplayResult([Exchange("GET", "/")], [], [])));

        md.ShouldContain("Not measured: no scan of the legacy app was given");
    }

    [Fact]
    public void Quelvo_report_reads_the_scan_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), "quelvo-cov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var result = Path.Combine(folder, "result.json");
            ReplayOutput.WriteJsonFile(new ReplayResult([Exchange("GET", "/")], [], []), result);
            var scan = Path.Combine(folder, "scan.json");
            using (var scanOut = new StringWriter())
            {
                ScanOutput.WriteJson(new ScanResult(new Inventory("x", [], []), []) { Actions = Actions }, scanOut);
                File.WriteAllText(scan, scanOut.ToString());
            }

            using var output = new StringWriter();
            using var error = new StringWriter();
            CliApp.Run(["report", result, "--app", "Shop", "--scan", scan, "--date", "2026-12-06"], output, error).ShouldBe(0);
            output.ToString().ShouldContain("| Actions reached by a replayed request | 1 |");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
