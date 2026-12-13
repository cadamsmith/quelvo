using System.Globalization;
using System.Text;
using Quelvo.Core;
using Quelvo.Replay;

namespace Quelvo.Report;

/// <summary>
/// The migration confidence report (ADR 0040): the evidence a buyer gets that behavior did not change. It is built from
/// one <c>quelvo replay</c> result and adds no number of its own, so every number in it comes from a real run.
/// </summary>
public sealed record ConfidenceReport(string AppName, DateOnly Date, ReplayResult Replay)
{
    /// <summary>The legacy app's scan (ADR 0067). Without it the report says route coverage was not measured.</summary>
    public ScanResult? Scan { get; init; }
}

public interface IReportGenerator
{
    string Format { get; }

    string Generate(ConfidenceReport report);
}

/// <summary>
/// Markdown for a reader who never ran replay: the verdict, what was replayed, every open difference, every accepted
/// difference grouped by its reason, the harmless ones counted by field, and what the run does not cover.
/// </summary>
public sealed class MarkdownReportGenerator : IReportGenerator
{
    /// <summary>How much of each side of an open difference the report shows; the replay JSON has everything.</summary>
    public const int MaxValueLength = 120;

    /// <summary>How many fields or requests a group lists before it says "and N more".</summary>
    public const int MaxListed = 5;

    private const string CookieHeader = "header:Cookie";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string Format => "markdown";

    public string Generate(ConfidenceReport report)
    {
        var replay = report.Replay;
        var (labels, Label) = Labeller(replay);

        var meaningful = replay.Diffs.Where(d => d.Classification == DiffClassification.Meaningful).ToList();
        var accepted = replay.Diffs.Where(d => d.Classification == DiffClassification.Accepted).ToList();
        var harmless = replay.Diffs.Where(d => d.Classification == DiffClassification.Harmless).ToList();

        var md = new StringBuilder();
        md.AppendLine(Inv, $"# Migration confidence report: {report.AppName}");
        md.AppendLine();
        md.AppendLine(Inv, $"Date: {report.Date:yyyy-MM-dd}");
        md.AppendLine();
        md.AppendLine(
            "Quelvo sent the recorded requests to the legacy app and to the migrated app" +
            (replay.DatabaseCompared ? ", each starting from the same database state," : "") +
            " and compared what each one did. Every number below comes from that run.");
        md.AppendLine();
        AppendVerdict(md, replay, meaningful.Count);

        md.AppendLine("## What was replayed");
        md.AppendLine();
        md.AppendLine("| | |");
        md.AppendLine("|---|---|");
        md.AppendLine(Inv, $"| Requests replayed | {replay.RequestsReplayed} |");
        md.AppendLine(Inv, $"| Distinct requests (method and URL) | {labels.Values.Distinct(StringComparer.Ordinal).Count()} |");
        md.AppendLine(Inv, $"| Requests not sent | {replay.Skipped.Count} |");
        md.AppendLine(Inv, $"| Requests without a response from either app | {replay.RequestsWithErrors} |");
        md.AppendLine(Inv, $"| Database side effects | {(replay.DatabaseCompared ? "compared at the end of each pass" : "not compared")} |");
        md.AppendLine(Inv, $"| Calls to other services and email | {StubCell(replay)} |");
        md.AppendLine(Inv, $"| Files written to disk | {FileCell(replay)} |");
        if (replay.SignIns.Count > 0)
        {
            var perTarget = replay.SignIns
                .GroupBy(s => s.Target, StringComparer.Ordinal)
                .Select(g => string.Create(Inv, $"{g.Key} {g.Count(s => s.Succeeded)} of {g.Count()}"));
            md.AppendLine(Inv, $"| Sign-ins that succeeded | {Cell(string.Join(", ", perTarget))} |");
        }

        md.AppendLine();

        md.AppendLine("## Differences");
        md.AppendLine();
        md.AppendLine("| Open | Accepted, with a reason | Harmless (known noise) |");
        md.AppendLine("|---|---|---|");
        md.AppendLine(Inv, $"| {meaningful.Count} | {accepted.Count} | {harmless.Count} |");
        md.AppendLine();
        var withOpen = meaningful.Select(d => d.ExchangeId).ToHashSet(StringComparer.Ordinal);
        md.AppendLine(Inv, $"Requests with no open difference: {replay.Exchanges.Count(e => !withOpen.Contains(e.ExchangeId))} of {replay.RequestsReplayed}.");
        md.AppendLine();

        md.AppendLine("## Open differences");
        md.AppendLine();
        if (meaningful.Count == 0)
        {
            md.AppendLine("None.");
        }

        foreach (var group in meaningful.GroupBy(d => d.ExchangeId, StringComparer.Ordinal))
        {
            md.AppendLine(Inv, $"- {Code(Label(group.Key))}");
            foreach (var diff in group)
            {
                md.AppendLine(Inv, $"  - {diff.Field}: legacy {Value(diff.Legacy)}, migrated {Value(diff.Migrated)}");
            }
        }

        md.AppendLine();

        md.AppendLine("## Accepted differences");
        md.AppendLine();
        md.AppendLine("Differences between the two apps that were reviewed and accepted for this app, each with its reason.");
        md.AppendLine();
        if (accepted.Count == 0)
        {
            md.AppendLine("None.");
        }

        foreach (var group in accepted
            .GroupBy(d => string.IsNullOrWhiteSpace(d.Reason) ? "No reason given" : d.Reason, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var requests = group.Select(d => Label(d.ExchangeId)).Distinct(StringComparer.Ordinal).ToList();
            var fields = group.Select(d => FieldKind(d.Field)).Distinct(StringComparer.Ordinal).ToList();
            md.AppendLine(Inv, $"- **{OneLine(group.Key)}** ({Plural(group.Count(), "difference")} on {Plural(requests.Count, "request")})");
            md.AppendLine(Inv, $"  - Fields: {Listed(fields)}");
            md.AppendLine(Inv, $"  - Requests: {Listed(requests)}");
        }

        md.AppendLine();

        md.AppendLine("## Harmless differences");
        md.AppendLine();
        md.AppendLine(
            "Differences replay is built to expect between any two runs or any two platforms: dates and IDs generated " +
            "during the run, antiforgery tokens, framework cookies the new platform renamed, each app's own host name, " +
            "and headers that only name or describe the server, such as Server and X-Powered-By. They are counted here " +
            "and not held against the migration.");
        md.AppendLine();
        if (harmless.Count == 0)
        {
            md.AppendLine("None.");
        }
        else
        {
            md.AppendLine("| Field | Differences | Requests |");
            md.AppendLine("|---|---|---|");
            foreach (var group in harmless
                .GroupBy(d => FieldKind(d.Field), StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var requests = group.Select(d => d.ExchangeId).Distinct(StringComparer.Ordinal).Count();
                md.AppendLine(Inv, $"| {Cell(group.Key)} | {group.Count()} | {requests} |");
            }
        }

        md.AppendLine();

        AppendCoverage(md, report.Scan, replay);

        md.AppendLine("## What this report does not cover");
        md.AppendLine();
        foreach (var limit in Limits(replay, Label, report.Scan))
        {
            md.Append("- ").AppendLine(limit);
        }

        return md.ToString();
    }

    /// <summary>How the report names a request: its method and URL, or a fixed phrase for the non-request exchange ids.</summary>
    internal static (Dictionary<string, string> Labels, Func<string, string> Label) Labeller(ReplayResult replay)
    {
        var labels = replay.Exchanges
            .GroupBy(e => e.ExchangeId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Method + " " + g.First().PathAndQuery, StringComparer.Ordinal);
        string Label(string exchangeId) =>
            exchangeId == ReplayResult.DatabaseExchangeId ? "database, end of pass"
            : exchangeId == ReplayResult.SideEffectsExchangeId ? "calls to stand-ins outside any request"
            : exchangeId == ReplayResult.FilesExchangeId ? "files on disk, end of pass"
            : labels.TryGetValue(exchangeId, out var label) ? label
            : exchangeId;
        return (labels, Label);
    }

    /// <summary>Route coverage (ADR 0067): which of the scanned actions the replayed requests reached, and which roles they ask for.</summary>
    private static void AppendCoverage(StringBuilder md, ScanResult? scan, ReplayResult replay)
    {
        md.AppendLine("## Route coverage");
        md.AppendLine();
        if (scan is null || scan.Actions.Count == 0)
        {
            md.AppendLine(scan is null
                ? "Not measured: no scan of the legacy app was given (`quelvo report --scan`)."
                : "Not measured: the scan found no controller actions.");
            md.AppendLine();
            return;
        }

        var coverage = RouteCoverage.Compute(scan.Actions, replay.Exchanges);
        var reached = coverage.Actions.Where(c => c.Requests > 0).ToList();
        var missed = coverage.Actions.Where(c => c.Requests == 0).ToList();
        md.AppendLine(
            "Which actions in the legacy source the recorded requests reached. A request is matched by attribute routes and " +
            "the default MVC and Web API routes; routes registered in code are not read.");
        md.AppendLine();
        md.AppendLine("| | |");
        md.AppendLine("|---|---|");
        md.AppendLine(Inv, $"| Actions in the source | {coverage.Actions.Count} |");
        md.AppendLine(Inv, $"| Actions reached by a replayed request | {reached.Count} |");
        md.AppendLine(Inv, $"| Actions no replayed request reached | {missed.Count} |");
        md.AppendLine(Inv, $"| Replayed requests matched to an action | {coverage.MatchedRequests} of {replay.RequestsReplayed} |");
        md.AppendLine();

        var roled = coverage.Actions.Where(c => c.Action.Roles.Count > 0 || c.Action.RequiresSignIn).ToList();
        md.AppendLine("### Roles");
        md.AppendLine();
        if (roled.Count == 0)
        {
            md.AppendLine("No action asks for a sign-in or a role.");
        }
        else
        {
            md.AppendLine(
                "Roles come from `[Authorize]` in the source. Replay knows which accounts signed in, not their roles, so a role " +
                "counts as exercised when a request reached an action that asks for it.");
            md.AppendLine();
            md.AppendLine("| Asks for | Actions | Reached | Missed |");
            md.AppendLine("|---|---|---|---|");
            var rows = roled
                .SelectMany(c => c.Action.Roles.Count > 0 ? c.Action.Roles.Select(r => ("role " + r, c)) : [("any signed-in user", c)])
                .GroupBy(x => x.Item1, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var g in rows)
            {
                md.AppendLine(Inv, $"| {Cell(g.Key)} | {g.Count()} | {g.Count(x => x.c.Requests > 0)} | {g.Count(x => x.c.Requests == 0)} |");
            }

            var signedIn = roled.Count(c => c.Requests > 0) > 0 && replay.SignIns.Count == 0;
            if (signedIn)
            {
                md.AppendLine();
                md.AppendLine("No sign-in was recorded in this run, so those requests may have been answered signed out.");
            }
        }

        md.AppendLine();
        md.AppendLine("### Actions no replayed request reached");
        md.AppendLine();
        if (missed.Count == 0)
        {
            md.AppendLine("None.");
        }

        foreach (var group in missed.GroupBy(c => c.Action.Controller, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var names = group.Select(c => c.Action.Action + (c.Action.Roles.Count > 0 ? " (" + string.Join(", ", c.Action.Roles) + ")" : ""))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            md.AppendLine(Inv, $"- {Code(group.Key)}: {string.Join(", ", names.Select(Code))}");
        }

        md.AppendLine();
        if (coverage.Unmatched.Count > 0)
        {
            md.AppendLine("### Replayed requests matched to no action");
            md.AppendLine();
            var shown = coverage.Unmatched.Select(e => e.Method + " " + e.PathAndQuery).Distinct(StringComparer.Ordinal).ToList();
            md.AppendLine(Inv, $"{Plural(coverage.Unmatched.Count, "request")}, on routes the scan could not read or on pages that are not controller actions: {Listed(shown)}.");
            md.AppendLine();
        }
    }

    private static void AppendVerdict(StringBuilder md, ReplayResult replay, int open)
    {
        var (headline, rest) = Verdict(replay, open);
        md.AppendLine(Inv, $"**{headline}** {rest}");
        md.AppendLine();
    }

    /// <summary>The verdict as a headline ("Result: clean.") and the sentence after it; shared with the HTML report.</summary>
    internal static (string Headline, string Detail) Verdict(ReplayResult replay, int open)
    {
        if (replay.Clean)
        {
            return ("Result: clean.",
                "Both apps answered every replayed request, and no difference between them is open: " +
                "each one is known noise, or was reviewed and accepted with the reason given below.");
        }

        var reasons = new List<string>();
        if (replay.RequestsReplayed == 0)
        {
            reasons.Add("no request was replayed");
        }

        if (open > 0)
        {
            reasons.Add(Plural(open, "open difference"));
        }

        if (replay.RequestsWithErrors > 0)
        {
            reasons.Add(Plural(replay.RequestsWithErrors, "request") + " without a response from one of the apps");
        }

        if (replay.SignInsFailed > 0)
        {
            reasons.Add(Plural(replay.SignInsFailed, "failed sign-in"));
        }

        if (replay.SideEffectsUnmatched > 0)
        {
            reasons.Add(Plural(replay.SideEffectsUnmatched, "call") + " that no stand-in service had an answer for");
        }

        return ("Result: not clean.", Capitalize(string.Join("; ", reasons)) + ". Each is listed below.");
    }

    internal static string StubCell(ReplayResult replay)
    {
        if (!replay.SideEffectsCompared)
        {
            return "not compared";
        }

        var compared = replay.SideEffects.Count(c => c.Compared);
        return string.Create(
            Inv,
            $"compared per request against stand-ins: {Plural(replay.SideEffects.Count, "call")}, {compared} compared, {replay.SideEffectsUnmatched} unanswered");
    }

    /// <summary>The "Files written to disk" cell (ADR 0072).</summary>
    internal static string FileCell(ReplayResult replay)
    {
        if (!replay.FilesCompared)
        {
            return "not compared";
        }

        var perTarget = replay.FilesWritten
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .Select(g => string.Create(Inv, $"{g.Key} {g.Count()}"));
        return replay.FilesWritten.Count == 0
            ? "compared at the end of each pass; neither app wrote a file"
            : "compared at the end of each pass; files written or removed: " + string.Join(", ", perTarget);
    }

    /// <summary>Scan rules for parts Quelvo leaves unmigrated by design (ADR 0224); the report lists each one it finds.</summary>
    internal static readonly IReadOnlySet<string> NotMigratedRules = new HashSet<string>(StringComparer.Ordinal) { "QV3008" };

    internal static IEnumerable<string> Limits(ReplayResult replay, Func<string, string> label, ScanResult? scan)
    {
        var scanned = scan is not null;
        foreach (var finding in scan?.Findings.Where(f => NotMigratedRules.Contains(f.RuleId)) ?? [])
        {
            yield return string.Create(Inv, $"Not migrated by design: {finding.Title.Split(" → ")[0]}, the folder {finding.Location} ({finding.Count} templates). ")
                         + "Its pages are not part of the migrated app, so replayed requests to them are expected to differ (ADR 0224).";
        }

        yield return string.Create(Inv, $"Only the {Plural(replay.RequestsReplayed, "recorded request")} above. Pages, inputs and user roles that the recording did not exercise were not compared.")
            + (scanned ? " Route coverage above lists the actions it missed." : " No scan was given, so which actions it missed is not measured.");

        if (!replay.DatabaseCompared)
        {
            yield return "Database side effects: no databases were given, so what each app wrote was not compared.";
        }

        var files = replay.FilesCompared
            ? " Files on disk were compared only in the folders given."
            : " Files on disk were not compared.";
        yield return (replay.SideEffectsCompared
            ? "Calls to other services and email were compared only as far as the stubs file covers them; other side effects outside HTTP and the database were not compared."
            : "Side effects outside HTTP and the database, such as email and calls to other services, were not compared.") + files;

        // Replay sends each session's own cookies in place of the recorded Cookie header (ADR 0030), so a redacted
        // Cookie header was filled in, though replay still lists it as redacted.
        var unfilled = replay.Exchanges
            .Select(e => e.Redacted.Where(n => !string.Equals(n, CookieHeader, StringComparison.OrdinalIgnoreCase)).ToList())
            .Where(names => names.Count > 0)
            .ToList();
        if (unfilled.Count > 0)
        {
            var names = unfilled
                .SelectMany(n => n)
                .GroupBy(n => n, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => string.Create(Inv, $"{Code(g.Key)} ({g.Count()})"));
            yield return string.Create(
                Inv,
                $"{Plural(unfilled.Count, "request")} went out without inputs the recorder removed (passwords, personal data, and headers it has no rule for), because replay could not fill them back in: {string.Join(", ", names)}. Where such an input matters to the app, a match on that request proves less.");
        }

        foreach (var skipped in replay.Skipped)
        {
            yield return string.Create(Inv, $"Not sent: {Code(skipped.Method + " " + skipped.PathAndQuery)} ({OneLine(skipped.Reason)}).");
        }

        foreach (var signIn in replay.SignIns.Where(s => !s.Succeeded))
        {
            yield return string.Create(
                Inv,
                $"Sign-in as {Code(signIn.UserName)} failed on {signIn.Target} ({label(signIn.ExchangeId)}), so the requests after it were compared signed out.");
        }
    }

    /// <summary>One row per kind of field: a body counts once however many regions differ, a table once per table.</summary>
    internal static string FieldKind(string field)
    {
        if (field.StartsWith("body", StringComparison.Ordinal))
        {
            return "body";
        }

        if (field.StartsWith("db ", StringComparison.Ordinal))
        {
            var parts = field.Split(' ', 3);
            return parts.Length >= 2 ? parts[0] + " " + parts[1] : field;
        }

        return field;
    }

    internal static string Listed(IReadOnlyList<string> items)
    {
        var shown = string.Join(", ", items.Take(MaxListed).Select(Code));
        return items.Count > MaxListed
            ? string.Create(Inv, $"{shown}, and {items.Count - MaxListed} more")
            : shown;
    }

    private static string Value(string? value) => value is null ? "(none)" : Code(Shorten(value));

    internal static string Shorten(string value)
    {
        var oneLine = OneLine(value);
        return oneLine.Length <= MaxValueLength ? oneLine : string.Concat(oneLine.AsSpan(0, MaxValueLength), "…");
    }

    internal static string OneLine(string value) => value.ReplaceLineEndings(" ").Trim();

    /// <summary>Inline code that survives backticks in the value.</summary>
    private static string Code(string value)
    {
        var text = OneLine(value);
        if (text.Length == 0)
        {
            return "(empty)";
        }

        return text.Contains('`', StringComparison.Ordinal) ? "`` " + text + " ``" : "`" + text + "`";
    }

    private static string Cell(string value) => OneLine(value).Replace("|", "\\|", StringComparison.Ordinal);

    internal static string Plural(int count, string noun) =>
        string.Create(Inv, $"{count} {noun}{(count == 1 ? "" : "s")}");

    internal static string Capitalize(string value) =>
        value.Length == 0 ? value : string.Concat(char.ToUpperInvariant(value[0]).ToString(), value.AsSpan(1));
}
