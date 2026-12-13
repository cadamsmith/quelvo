using Quelvo.Core;
using Quelvo.Replay;
using Quelvo.Report;

namespace Quelvo.Cli.Tests;

public sealed class HtmlReportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "quelvo-html-" + Guid.NewGuid().ToString("N"));

    public HtmlReportTests() => Directory.CreateDirectory(folder);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static ReplayedExchange Exchange(string id, string method, string path)
    {
        var response = new ResponseSnapshot(200, new Dictionary<string, string>(), "x");
        return new ReplayedExchange(id, method, path, response, response, [], []);
    }

    private static string Html(ReplayResult replay, ScanResult? scan = null, string app = "Shop") =>
        new HtmlReportGenerator().Generate(new ConfidenceReport(app, new DateOnly(2026, 12, 6), replay) { Scan = scan });

    [Fact]
    public void A_clean_run_gives_a_clean_verdict_and_the_same_numbers_as_markdown()
    {
        var replay = new ReplayResult(
            [Exchange("e1", "GET", "/Catalog"), Exchange("e2", "POST", "/Catalog/Edit/13")],
            [],
            [
                new Diff("e1", "header Date", "a", "b", DiffClassification.Harmless),
                new Diff("e2", "body line 1", "x", "", DiffClassification.Accepted, "The 302 body is never shown"),
            ]);

        var html = Html(replay);

        html.ShouldStartWith("<!DOCTYPE html>");
        html.ShouldContain("<title>Migration confidence report: Shop</title>");
        html.ShouldContain("Date: 2026-12-06");
        html.ShouldContain("class=\"verdict clean\"");
        html.ShouldContain("<strong>Result: clean.</strong>");
        html.ShouldContain("<th scope=\"row\">Requests replayed</th><td class=\"num\">2</td>");
        html.ShouldContain("<strong>The 302 body is never shown</strong> (1 difference on 1 request)");
        html.ShouldContain("<code>POST /Catalog/Edit/13</code>");
        html.ShouldContain("<td>header Date</td><td class=\"num\">1</td><td class=\"num\">1</td>");
        html.ShouldContain("Requests with no open difference: 2 of 2.");
    }

    [Fact]
    public void An_open_difference_is_listed_and_the_verdict_is_not_clean()
    {
        var replay = new ReplayResult(
            [Exchange("e1", "GET", "/api/items")], [],
            [new Diff("e1", "body $.price", "12.50", "12.5", DiffClassification.Meaningful)]);

        var html = Html(replay);

        html.ShouldContain("class=\"verdict unclean\"");
        html.ShouldContain("1 open difference");
        html.ShouldContain("<li>body $.price: legacy <code>12.50</code>, migrated <code>12.5</code></li>");
    }

    [Fact]
    public void Values_from_the_run_are_encoded_so_a_response_body_cannot_inject_markup()
    {
        var replay = new ReplayResult(
            [Exchange("e1", "GET", "/x?a=<script>alert(1)</script>")], [],
            [new Diff("e1", "body line 1", "<img src=x onerror=alert(1)>", "\"&'", DiffClassification.Meaningful)]);

        var html = Html(replay, app: "<b>Shop</b>");

        html.ShouldNotContain("<script>alert");
        html.ShouldNotContain("<img src=x");
        html.ShouldNotContain("<b>Shop</b>");
        html.ShouldContain("&lt;img src=x onerror=alert(1)&gt;");
        html.ShouldContain("&lt;b&gt;Shop&lt;/b&gt;");

        // The only script-ish text allowed is the encoded kind; the file has no script element and no external requests.
        html.ShouldNotContain("<script");
        html.ShouldNotContain("http://");
        html.ShouldNotContain("https://");
    }

    [Fact]
    public void Route_coverage_shows_reached_and_missed_actions_and_roles()
    {
        ActionInfo Mvc(string controller, string action, string[]? roles = null) =>
            new("Shop.csproj", controller, action, false, [], null, roles ?? [], roles is { Length: > 0 });
        var scan = new ScanResult(new Inventory("x", [], []), [])
        {
            Actions = [Mvc("Home", "Index"), Mvc("Catalog", "Edit", ["Admin"]), Mvc("Orders", "Index")],
        };
        var replay = new ReplayResult([Exchange("e1", "GET", "/Catalog/Edit/1"), Exchange("e2", "GET", "/")], [], []);

        var html = Html(replay, scan);

        html.ShouldContain("<th scope=\"row\">Actions in the source</th><td class=\"num\">3</td>");
        html.ShouldContain("<th scope=\"row\">Actions reached by a replayed request</th><td class=\"num\">2</td>");
        html.ShouldContain("<td>role Admin</td><td class=\"num\">1</td><td class=\"num\">1</td><td class=\"num\">0</td>");
        html.ShouldContain("<li><code>Orders</code>: <code>Index</code></li>");
    }

    [Fact]
    public void Without_a_scan_the_report_says_coverage_was_not_measured()
    {
        Html(new ReplayResult([Exchange("e1", "GET", "/")], [], []))
            .ShouldContain("Not measured: no scan of the legacy app was given (<code>quelvo report --scan</code>).");
    }

    [Fact]
    public void Quelvo_report_format_html_writes_the_html_and_markdown_stays_the_default()
    {
        var result = Path.Combine(folder, "result.json");
        ReplayOutput.WriteJsonFile(new ReplayResult([Exchange("e1", "GET", "/")], [], []), result);

        string Run(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            CliApp.Run(args, output, error).ShouldBe(0);
            return output.ToString();
        }

        Run("report", result, "--app", "Shop", "--format", "html").ShouldStartWith("<!DOCTYPE html>");
        Run("report", result, "--app", "Shop").ShouldStartWith("# Migration confidence report: Shop");
    }
}
