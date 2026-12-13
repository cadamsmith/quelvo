using Quelvo.Replay;

namespace Quelvo.Cli.Tests;

public sealed class ReportCommandTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "quelvo-report-cli-" + Guid.NewGuid().ToString("N"));

    public ReportCommandTests() => Directory.CreateDirectory(folder);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static ReplayedExchange Exchange(string id, string method, string path, params string[] redacted)
    {
        var headers = new Dictionary<string, string> { ["Content-Type"] = "text/html" };
        return new ReplayedExchange(
            id, method, path, new ResponseSnapshot(200, headers, "<p>same</p>"), new ResponseSnapshot(200, headers, "<p>same</p>"),
            redacted, []);
    }

    /// <summary>A clean run: three requests, two accepted diffs sharing one reason, harmless noise, a database compared.</summary>
    private static ReplayResult CleanResult() => new(
        [
            Exchange("e1", "GET", "/Catalog", "header:User-Agent"),
            Exchange("e2", "POST", "/Catalog/Edit/13", "header:User-Agent", "form:Password"),
            Exchange("e3", "GET", "/Catalog", "header:Cookie"),
        ],
        [],
        [
            new Diff("e1", "header Date", "Thu, 26 Nov 2026", "Fri, 27 Nov 2026", DiffClassification.Harmless),
            new Diff("e2", "header Date", "Thu, 26 Nov 2026", "Fri, 27 Nov 2026", DiffClassification.Harmless),
            new Diff("e2", "body line 4", "<input value=\"a\">", "<input value=\"b\">", DiffClassification.Harmless),
            new Diff("e2", "body line 9", "<input value=\"c\">", "<input value=\"d\">", DiffClassification.Harmless),
            new Diff("e2", "header Content-Type", "text/html; charset=utf-8", "text/html", DiffClassification.Accepted, "The 302 body is never shown"),
            new Diff("e3", "body line 1", "Object moved", "", DiffClassification.Accepted, "The 302 body is never shown"),
        ],
        DatabaseCompared: true);

    private string Write(ReplayResult result)
    {
        var path = Path.Combine(folder, "result.json");
        ReplayOutput.WriteJsonFile(result, path);
        return path;
    }

    [Fact]
    public void A_written_result_reads_back_with_the_same_counts_and_diffs()
    {
        var original = CleanResult() with
        {
            SignIns = [new SignInAttempt("legacy", "staff", "e2", Recorded: true, StatusCode: 302, Succeeded: true)],
        };

        var read = ReplayOutput.FromJson(ReplayOutput.ToJson(original));

        read.RequestsReplayed.ShouldBe(3);
        read.RequestsWithRedactedInput.ShouldBe(3);
        read.DatabaseCompared.ShouldBeTrue();
        read.Clean.ShouldBeTrue();
        read.Diffs.Count.ShouldBe(6);
        read.Diffs[4].Classification.ShouldBe(DiffClassification.Accepted);
        read.Diffs[4].Reason.ShouldBe("The 302 body is never shown");
        read.Exchanges[1].Redacted.ShouldBe(new[] { "header:User-Agent", "form:Password" });
        read.Exchanges[0].Legacy.Headers["Content-Type"].ShouldBe("text/html");
        read.SignIns.Single().UserName.ShouldBe("staff");
    }

    [Fact]
    public void A_clean_result_gives_a_clean_report_with_accepted_diffs_grouped_by_reason()
    {
        var (exitCode, output, error) = Run("report", Write(CleanResult()), "--app", "LegacyShop", "--date", "2026-11-27");

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain("# Migration confidence report: LegacyShop");
        output.ShouldContain("Date: 2026-11-27");
        output.ShouldContain("each starting from the same database state");
        output.ShouldContain("**Result: clean.**");
        output.ShouldContain("| Requests replayed | 3 |");
        output.ShouldContain("| Distinct requests (method and URL) | 2 |");
        output.ShouldContain("| Database side effects | compared at the end of each pass |");
        output.ShouldContain("| 0 | 2 | 4 |");
        output.ShouldContain("Requests with no open difference: 3 of 3.");
        output.ShouldContain("- **The 302 body is never shown** (2 differences on 2 requests)");
        output.ShouldContain("  - Fields: `header Content-Type`, `body`");
        output.ShouldContain("  - Requests: `POST /Catalog/Edit/13`, `GET /Catalog`");

        // Two body regions on one request count as one kind of field, on one request.
        output.ShouldContain("| body | 2 | 1 |");
        output.ShouldContain("| header Date | 2 | 2 |");

        // The Cookie header is replaced by each session's own cookies (ADR 0030), so it is not an input left out.
        output.ShouldContain("2 requests went out without inputs the recorder removed");
        output.ShouldContain("`header:User-Agent` (2), `form:Password` (1).");
        output.ShouldNotContain("header:Cookie");
        output.ShouldNotContain("no databases were given");
    }

    [Fact]
    public void Stubbed_side_effects_are_counted_and_an_unanswered_call_makes_it_not_clean()
    {
        var result = CleanResult() with
        {
            SideEffectsCompared = true,
            SideEffects =
            [
                new SideEffectCall("legacy", "e1", "http", "GET /roles/x", null, Compared: false, Unmatched: false),
                new SideEffectCall("legacy", "e2", "smtp", "mail to ops@example.test: Saved", "text", Compared: true, Unmatched: false),
                new SideEffectCall("migrated", "e2", "http", "POST /audit", null, Compared: true, Unmatched: true),
            ],
        };

        var (_, output, _) = Run("report", Write(result), "--app", "LegacyShop");

        output.ShouldContain("| Calls to other services and email | compared per request against stand-ins: 3 calls, 2 compared, 1 unanswered |");
        output.ShouldContain("1 call that no stand-in service had an answer for");
        output.ShouldContain("compared only as far as the stubs file covers them");
    }

    [Fact]
    public void Side_effect_differences_are_listed_on_one_line_under_their_request()
    {
        var result = CleanResult() with
        {
            Diffs =
            [
                new Diff("e2", "side-effect 1", "smtp mail to ops@example.test: Saved\ntext:\n12 trips", "smtp mail to ops@example.test: Saved\ntext:\n11 trips", DiffClassification.Meaningful),
                new Diff(ReplayResult.SideEffectsExchangeId, "side-effect 1", "smtp mail to ops@example.test: Error", null, DiffClassification.Meaningful),
            ],
            SideEffectsCompared = true,
        };

        var (_, output, _) = Run("report", Write(result), "--app", "LegacyShop");

        output.ShouldContain("- `POST /Catalog/Edit/13`");
        output.ShouldContain("  - side-effect 1: legacy `smtp mail to ops@example.test: Saved text: 12 trips`, migrated `smtp mail to ops@example.test: Saved text: 11 trips`");
        output.ShouldContain("- `calls to stand-ins outside any request`");
        output.ShouldContain("  - side-effect 1: legacy `smtp mail to ops@example.test: Error`, migrated (none)");
    }

    [Fact]
    public void Without_stubs_the_report_says_other_services_and_email_were_not_compared()
    {
        var (_, output, _) = Run("report", Write(CleanResult()), "--app", "LegacyShop");

        output.ShouldContain("| Calls to other services and email | not compared |");
        output.ShouldContain("Side effects outside HTTP and the database, such as email and calls to other services, were not compared. Files on disk were not compared.");
        output.ShouldContain("| Files written to disk | not compared |");
    }

    [Fact]
    public void With_folders_the_report_counts_the_files_each_app_wrote_and_labels_file_diffs()
    {
        var result = CleanResult() with
        {
            Diffs = [new Diff(ReplayResult.FilesExchangeId, "file exports/march.csv line 2", "a", "b", DiffClassification.Meaningful)],
            FilesCompared = true,
            FilesWritten = [new WrittenFile("legacy", "/l", "exports/march.csv", FileChangeKind.Added, 10),
                new WrittenFile("migrated", "/m", "exports/march.csv", FileChangeKind.Added, 12)],
        };

        var (_, output, _) = Run("report", Write(result), "--app", "LegacyShop");

        output.ShouldContain("| Files written to disk | compared at the end of each pass; files written or removed: legacy 1, migrated 1 |");
        output.ShouldContain("files on disk, end of pass");
        output.ShouldContain("Files on disk were compared only in the folders given.");
    }

    [Fact]
    public void A_result_that_is_not_clean_lists_each_open_diff_and_failed_sign_in()
    {
        var result = new ReplayResult(
            [Exchange("e1", "GET", "/api/items")],
            [new SkippedExchange("e2", "POST", "/upload", "multipart body not recorded")],
            [new Diff("e1", "body $.price", "12.50", "12.5", DiffClassification.Meaningful)])
        {
            SignIns = [new SignInAttempt("migrated", "staff", "e1", Recorded: false, StatusCode: 200, Succeeded: false, Error: "no cookie set")],
        };

        var (exitCode, output, _) = Run("report", Write(result), "--app", "LegacyShop");

        exitCode.ShouldBe(0);
        output.ShouldContain("**Result: not clean.** 1 open difference; 1 failed sign-in. Each is listed below.");
        output.ShouldContain("- `GET /api/items`");
        output.ShouldContain("  - body $.price: legacy `12.50`, migrated `12.5`");
        output.ShouldContain("| Sign-ins that succeeded | migrated 0 of 1 |");
        output.ShouldContain("Requests with no open difference: 0 of 1.");
        output.ShouldContain("no databases were given");
        output.ShouldContain("Not sent: `POST /upload` (multipart body not recorded).");
        output.ShouldContain("Sign-in as `staff` failed on migrated (GET /api/items)");
        output.ShouldNotContain("each starting from the same database state");
    }

    [Fact]
    public void Out_writes_the_report_to_a_file()
    {
        var reportPath = Path.Combine(folder, "reports", "report.md");

        var (exitCode, output, _) = Run("report", Write(CleanResult()), "--app", "LegacyShop", "--out", reportPath);

        exitCode.ShouldBe(0);
        output.ShouldContain("Report written to");
        File.ReadAllText(reportPath).ShouldStartWith("# Migration confidence report: LegacyShop");
    }

    [Fact]
    public void A_missing_file_a_bad_file_and_a_bad_date_fail_cleanly()
    {
        Run("report", Path.Combine(folder, "nope.json"), "--app", "X").ExitCode.ShouldBe(1);

        var bad = Path.Combine(folder, "bad.json");
        File.WriteAllText(bad, "not json");
        var (exitCode, _, error) = Run("report", bad, "--app", "X");
        exitCode.ShouldBe(1);
        error.ShouldContain("Not a replay result file");

        Run("report", Write(CleanResult()), "--app", "X", "--date", "27/11/2026").ExitCode.ShouldBe(1);
    }
}
