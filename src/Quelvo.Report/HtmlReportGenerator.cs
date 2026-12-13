using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Quelvo.Core;
using Quelvo.Replay;

namespace Quelvo.Report;

/// <summary>
/// The confidence report as one self-contained HTML file (inline CSS, no script, no external fonts or requests), styled
/// like the website. It shows the same sections and numbers as <see cref="MarkdownReportGenerator"/>, which it shares its
/// wording and helpers with. Every value from the run is HTML-encoded.
/// </summary>
public sealed partial class HtmlReportGenerator : IReportGenerator
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string Format => "html";

    public string Generate(ConfidenceReport report)
    {
        var replay = report.Replay;
        var (labels, label) = MarkdownReportGenerator.Labeller(replay);
        var meaningful = replay.Diffs.Where(d => d.Classification == DiffClassification.Meaningful).ToList();
        var accepted = replay.Diffs.Where(d => d.Classification == DiffClassification.Accepted).ToList();
        var harmless = replay.Diffs.Where(d => d.Classification == DiffClassification.Harmless).ToList();

        var h = new StringBuilder();
        h.AppendLine("<!DOCTYPE html>");
        h.AppendLine("<html lang=\"en\">");
        h.AppendLine("<head>");
        h.AppendLine("<meta charset=\"utf-8\">");
        h.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        h.AppendLine(Inv, $"<title>Migration confidence report: {E(report.AppName)}</title>");
        h.AppendLine("<style>");
        h.AppendLine(Css);
        h.AppendLine("</style>");
        h.AppendLine("</head>");
        h.AppendLine("<body>");
        h.AppendLine("<main class=\"wrap\">");
        h.AppendLine("<header>");
        h.AppendLine("<p class=\"eyebrow\">Migration confidence report</p>");
        h.AppendLine(Inv, $"<h1>{E(report.AppName)}</h1>");
        h.AppendLine(Inv, $"<p class=\"muted\">Date: {report.Date:yyyy-MM-dd}</p>");
        h.AppendLine("</header>");

        h.AppendLine(Inv, $"<p class=\"lede\">{E("Quelvo sent the recorded requests to the legacy app and to the migrated app" +
            (replay.DatabaseCompared ? ", each starting from the same database state," : "") +
            " and compared what each one did. Every number below comes from that run.")}</p>");

        var (headline, rest) = MarkdownReportGenerator.Verdict(replay, meaningful.Count);
        h.AppendLine(Inv, $"<p class=\"verdict {(replay.Clean ? "clean" : "unclean")}\"><strong>{E(headline)}</strong> {E(rest)}</p>");

        // What was replayed
        h.AppendLine("<section>");
        h.AppendLine("<h2>What was replayed</h2>");
        var rows = new List<(string, string)>
        {
            ("Requests replayed", E(replay.RequestsReplayed.ToString(Inv))),
            ("Distinct requests (method and URL)", E(labels.Values.Distinct(StringComparer.Ordinal).Count().ToString(Inv))),
            ("Requests not sent", E(replay.Skipped.Count.ToString(Inv))),
            ("Requests without a response from either app", E(replay.RequestsWithErrors.ToString(Inv))),
            ("Database side effects", E(replay.DatabaseCompared ? "compared at the end of each pass" : "not compared")),
            ("Calls to other services and email", E(MarkdownReportGenerator.StubCell(replay))),
            ("Files written to disk", E(MarkdownReportGenerator.FileCell(replay))),
        };
        if (replay.SignIns.Count > 0)
        {
            var perTarget = replay.SignIns
                .GroupBy(s => s.Target, StringComparer.Ordinal)
                .Select(g => string.Create(Inv, $"{g.Key} {g.Count(s => s.Succeeded)} of {g.Count()}"));
            rows.Add(("Sign-ins that succeeded", E(string.Join(", ", perTarget))));
        }

        AppendKeyValueTable(h, rows);
        h.AppendLine("</section>");

        // Differences
        var withOpen = meaningful.Select(d => d.ExchangeId).ToHashSet(StringComparer.Ordinal);
        h.AppendLine("<section>");
        h.AppendLine("<h2>Differences</h2>");
        h.AppendLine("<div class=\"stats\">");
        AppendStat(h, meaningful.Count, "Open", meaningful.Count == 0 ? "good" : "bad");
        AppendStat(h, accepted.Count, "Accepted, with a reason", "");
        AppendStat(h, harmless.Count, "Harmless (known noise)", "");
        h.AppendLine("</div>");
        h.AppendLine(Inv, $"<p>Requests with no open difference: {replay.Exchanges.Count(e => !withOpen.Contains(e.ExchangeId))} of {replay.RequestsReplayed}.</p>");
        h.AppendLine("</section>");

        // Open
        h.AppendLine("<section>");
        h.AppendLine("<h2>Open differences</h2>");
        if (meaningful.Count == 0)
        {
            h.AppendLine("<p>None.</p>");
        }
        else
        {
            h.AppendLine("<ul>");
            foreach (var group in meaningful.GroupBy(d => d.ExchangeId, StringComparer.Ordinal))
            {
                h.AppendLine(Inv, $"<li><code>{E(label(group.Key))}</code>");
                h.AppendLine("<ul>");
                foreach (var diff in group)
                {
                    h.AppendLine(Inv, $"<li>{E(diff.Field)}: legacy {Value(diff.Legacy)}, migrated {Value(diff.Migrated)}</li>");
                }

                h.AppendLine("</ul>");
                h.AppendLine("</li>");
            }

            h.AppendLine("</ul>");
        }

        h.AppendLine("</section>");

        // Accepted
        h.AppendLine("<section>");
        h.AppendLine("<h2>Accepted differences</h2>");
        h.AppendLine("<p>Differences between the two apps that were reviewed and accepted for this app, each with its reason.</p>");
        if (accepted.Count == 0)
        {
            h.AppendLine("<p>None.</p>");
        }
        else
        {
            h.AppendLine("<ul>");
            foreach (var group in accepted
                .GroupBy(d => string.IsNullOrWhiteSpace(d.Reason) ? "No reason given" : d.Reason, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var requests = group.Select(d => label(d.ExchangeId)).Distinct(StringComparer.Ordinal).ToList();
                var fields = group.Select(d => MarkdownReportGenerator.FieldKind(d.Field)).Distinct(StringComparer.Ordinal).ToList();
                h.AppendLine(Inv, $"<li><strong>{E(MarkdownReportGenerator.OneLine(group.Key))}</strong> ({E(MarkdownReportGenerator.Plural(group.Count(), "difference"))} on {E(MarkdownReportGenerator.Plural(requests.Count, "request"))})");
                h.AppendLine("<ul>");
                h.AppendLine(Inv, $"<li>Fields: {Inline(MarkdownReportGenerator.Listed(fields))}</li>");
                h.AppendLine(Inv, $"<li>Requests: {Inline(MarkdownReportGenerator.Listed(requests))}</li>");
                h.AppendLine("</ul>");
                h.AppendLine("</li>");
            }

            h.AppendLine("</ul>");
        }

        h.AppendLine("</section>");

        // Harmless
        h.AppendLine("<section>");
        h.AppendLine("<h2>Harmless differences</h2>");
        h.AppendLine("<p>" + E(
            "Differences replay is built to expect between any two runs or any two platforms: dates and IDs generated " +
            "during the run, antiforgery tokens, framework cookies the new platform renamed, each app's own host name, " +
            "and headers that only name or describe the server, such as Server and X-Powered-By. They are counted here " +
            "and not held against the migration.") + "</p>");
        if (harmless.Count == 0)
        {
            h.AppendLine("<p>None.</p>");
        }
        else
        {
            h.AppendLine("<table>");
            h.AppendLine("<thead><tr><th>Field</th><th class=\"num\">Differences</th><th class=\"num\">Requests</th></tr></thead>");
            h.AppendLine("<tbody>");
            foreach (var group in harmless
                .GroupBy(d => MarkdownReportGenerator.FieldKind(d.Field), StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var requests = group.Select(d => d.ExchangeId).Distinct(StringComparer.Ordinal).Count();
                h.AppendLine(Inv, $"<tr><td>{E(MarkdownReportGenerator.OneLine(group.Key))}</td><td class=\"num\">{group.Count()}</td><td class=\"num\">{requests}</td></tr>");
            }

            h.AppendLine("</tbody>");
            h.AppendLine("</table>");
        }

        h.AppendLine("</section>");

        AppendCoverage(h, report.Scan, replay);

        // Limits
        h.AppendLine("<section>");
        h.AppendLine("<h2>What this report does not cover</h2>");
        h.AppendLine("<ul>");
        foreach (var limit in MarkdownReportGenerator.Limits(replay, label, report.Scan is not null))
        {
            h.AppendLine(Inv, $"<li>{Inline(limit)}</li>");
        }

        h.AppendLine("</ul>");
        h.AppendLine("</section>");

        h.AppendLine("</main>");
        h.AppendLine("</body>");
        h.AppendLine("</html>");
        return h.ToString();
    }

    private static void AppendCoverage(StringBuilder h, ScanResult? scan, ReplayResult replay)
    {
        h.AppendLine("<section>");
        h.AppendLine("<h2>Route coverage</h2>");
        if (scan is null || scan.Actions.Count == 0)
        {
            h.AppendLine("<p>" + (scan is null
                ? "Not measured: no scan of the legacy app was given (<code>quelvo report --scan</code>)."
                : "Not measured: the scan found no controller actions.") + "</p>");
            h.AppendLine("</section>");
            return;
        }

        var coverage = RouteCoverage.Compute(scan.Actions, replay.Exchanges);
        var reached = coverage.Actions.Where(c => c.Requests > 0).ToList();
        var missed = coverage.Actions.Where(c => c.Requests == 0).ToList();
        h.AppendLine("<p>" + E(
            "Which actions in the legacy source the recorded requests reached. A request is matched by attribute routes and " +
            "the default MVC and Web API routes; routes registered in code are not read.") + "</p>");
        AppendKeyValueTable(h,
        [
            ("Actions in the source", E(coverage.Actions.Count.ToString(Inv))),
            ("Actions reached by a replayed request", E(reached.Count.ToString(Inv))),
            ("Actions no replayed request reached", E(missed.Count.ToString(Inv))),
            ("Replayed requests matched to an action", E(string.Create(Inv, $"{coverage.MatchedRequests} of {replay.RequestsReplayed}"))),
        ]);

        var roled = coverage.Actions.Where(c => c.Action.Roles.Count > 0 || c.Action.RequiresSignIn).ToList();
        h.AppendLine("<h3>Roles</h3>");
        if (roled.Count == 0)
        {
            h.AppendLine("<p>No action asks for a sign-in or a role.</p>");
        }
        else
        {
            h.AppendLine("<p>Roles come from <code>[Authorize]</code> in the source. Replay knows which accounts signed in, not their roles, " +
                "so a role counts as exercised when a request reached an action that asks for it.</p>");
            h.AppendLine("<table>");
            h.AppendLine("<thead><tr><th>Asks for</th><th class=\"num\">Actions</th><th class=\"num\">Reached</th><th class=\"num\">Missed</th></tr></thead>");
            h.AppendLine("<tbody>");
            var grouped = roled
                .SelectMany(c => c.Action.Roles.Count > 0 ? c.Action.Roles.Select(r => ("role " + r, c)) : [("any signed-in user", c)])
                .GroupBy(x => x.Item1, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var g in grouped)
            {
                h.AppendLine(Inv, $"<tr><td>{E(MarkdownReportGenerator.OneLine(g.Key))}</td><td class=\"num\">{g.Count()}</td><td class=\"num\">{g.Count(x => x.c.Requests > 0)}</td><td class=\"num\">{g.Count(x => x.c.Requests == 0)}</td></tr>");
            }

            h.AppendLine("</tbody>");
            h.AppendLine("</table>");
            if (roled.Any(c => c.Requests > 0) && replay.SignIns.Count == 0)
            {
                h.AppendLine("<p>No sign-in was recorded in this run, so those requests may have been answered signed out.</p>");
            }
        }

        h.AppendLine("<h3>Actions no replayed request reached</h3>");
        if (missed.Count == 0)
        {
            h.AppendLine("<p>None.</p>");
        }
        else
        {
            h.AppendLine("<ul>");
            foreach (var group in missed.GroupBy(c => c.Action.Controller, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var names = group.Select(c => c.Action.Action + (c.Action.Roles.Count > 0 ? " (" + string.Join(", ", c.Action.Roles) + ")" : ""))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                h.AppendLine(Inv, $"<li><code>{E(group.Key)}</code>: {string.Join(", ", names.Select(n => "<code>" + E(n) + "</code>"))}</li>");
            }

            h.AppendLine("</ul>");
        }

        if (coverage.Unmatched.Count > 0)
        {
            var shown = coverage.Unmatched.Select(e => e.Method + " " + e.PathAndQuery).Distinct(StringComparer.Ordinal).ToList();
            h.AppendLine("<h3>Replayed requests matched to no action</h3>");
            h.AppendLine(Inv, $"<p>{E(MarkdownReportGenerator.Plural(coverage.Unmatched.Count, "request"))}, on routes the scan could not read or on pages that are not controller actions: {Inline(MarkdownReportGenerator.Listed(shown))}.</p>");
        }

        h.AppendLine("</section>");
    }

    private static void AppendKeyValueTable(StringBuilder h, IEnumerable<(string Key, string EncodedValue)> rows)
    {
        h.AppendLine("<table>");
        h.AppendLine("<tbody>");
        foreach (var (key, value) in rows)
        {
            h.AppendLine(Inv, $"<tr><th scope=\"row\">{E(key)}</th><td class=\"num\">{value}</td></tr>");
        }

        h.AppendLine("</tbody>");
        h.AppendLine("</table>");
    }

    private static void AppendStat(StringBuilder h, int count, string caption, string tone) =>
        h.AppendLine(Inv, $"<div class=\"stat {tone}\"><span class=\"n\">{count}</span><span class=\"cap\">{E(caption)}</span></div>");

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private static string Value(string? value) =>
        value is null ? "(none)" : "<code>" + E(MarkdownReportGenerator.Shorten(value)) + "</code>";

    /// <summary>
    /// Turns the Markdown shared with the other generator into HTML: encodes everything first, then turns the backtick
    /// code spans (single or double, as Markdown's own <c>Code</c> writes them) into <c>code</c> elements.
    /// </summary>
    private static string Inline(string markdown) =>
        CodeSpan().Replace(E(markdown), m => "<code>" + m.Groups[2].Value + "</code>");

    [GeneratedRegex("(`+) ?(.+?) ?\\1(?!`)")]
    private static partial Regex CodeSpan();

    private const string Css = """
:root {
  --bg: #0b0d0c; --surface: #111513; --surface-2: #161b18; --line: #242b27;
  --text: #e7ece9; --muted: #9ba79f; --green: #4ade80; --green-dim: rgb(74 222 128 / 0.1);
  --red: #f87171; --red-dim: rgb(248 113 113 / 0.1);
  --sans: system-ui, -apple-system, 'Segoe UI', sans-serif;
  --mono: ui-monospace, 'SF Mono', Menlo, Consolas, monospace;
  color-scheme: dark;
}
*, *::before, *::after { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--text); font-family: var(--sans); font-size: 1rem; line-height: 1.6; }
.wrap { width: min(100% - 2.5rem, 56rem); margin-inline: auto; padding-block: 3rem 5rem; }
h1, h2, h3 { line-height: 1.15; letter-spacing: -0.02em; margin: 0; }
h1 { font-size: clamp(1.875rem, 4vw, 2.75rem); }
h2 { font-size: 1.5rem; margin-bottom: 1rem; }
h3 { font-size: 1.125rem; margin: 1.5rem 0 .5rem; }
section { border-top: 1px solid var(--line); margin-top: 2.5rem; padding-top: 2rem; }
p { margin: 0 0 1rem; }
ul { padding-left: 1.25rem; margin: 0 0 1rem; }
li { margin-bottom: .35rem; }
.eyebrow { font-family: var(--mono); font-size: .8125rem; color: var(--green); margin: 0 0 1rem; }
.eyebrow::before { content: '// '; color: var(--muted); }
.muted { color: var(--muted); margin-top: .5rem; }
.lede { color: var(--muted); font-size: 1.0625rem; margin-top: 2rem; }
.verdict { border: 1px solid var(--line); border-radius: 10px; padding: 1rem 1.25rem; background: var(--surface); }
.verdict.clean { border-color: var(--green); background: var(--green-dim); }
.verdict.unclean { border-color: var(--red); background: var(--red-dim); }
code { font-family: var(--mono); font-size: .875em; background: var(--surface-2); padding: .1em .35em; border-radius: 4px; overflow-wrap: anywhere; }
table { width: 100%; border-collapse: collapse; margin: 0 0 1rem; background: var(--surface); border: 1px solid var(--line); border-radius: 10px; }
th, td { text-align: left; padding: .55rem .9rem; border-bottom: 1px solid var(--line); vertical-align: top; }
thead th { color: var(--muted); font-weight: 500; font-size: .875rem; }
tbody tr:last-child th, tbody tr:last-child td { border-bottom: 0; }
tbody th { font-weight: 400; color: var(--muted); }
.num { text-align: right; font-family: var(--mono); }
.stats { display: grid; grid-template-columns: repeat(auto-fit, minmax(10rem, 1fr)); gap: 1rem; margin-bottom: 1rem; }
.stat { background: var(--surface); border: 1px solid var(--line); border-radius: 10px; padding: 1rem 1.25rem; }
.stat .n { display: block; font-family: var(--mono); font-size: 2rem; line-height: 1.1; }
.stat .cap { color: var(--muted); font-size: .875rem; }
.stat.good .n { color: var(--green); }
.stat.bad .n { color: var(--red); }
@media print { :root { color-scheme: light; --bg: #fff; --surface: #fff; --surface-2: #f2f4f3; --line: #d5dbd8; --text: #111; --muted: #555; --green: #166534; --red: #b91c1c; --green-dim: #f0fdf4; --red-dim: #fef2f2; } }
""";
}
