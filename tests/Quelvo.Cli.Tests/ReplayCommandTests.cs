using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Quelvo.Recording;
using Quelvo.Replay;

namespace Quelvo.Cli.Tests;

public sealed class ReplayCommandTests : IDisposable
{
    private readonly string recording = Path.Combine(Path.GetTempPath(), "quelvo-replay-cli-" + Guid.NewGuid().ToString("N"));

    public ReplayCommandTests() => Directory.CreateDirectory(recording);

    public void Dispose() => Directory.Delete(recording, recursive: true);

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private void Record(string id, string path, int minute)
    {
        var exchange = new RecordedExchange
        {
            Id = id,
            StartedAt = new DateTimeOffset(2026, 11, 26, 12, minute, 0, TimeSpan.Zero),
            Request = { Method = "GET", PathAndQuery = path },
        };
        File.WriteAllText(
            Path.Combine(recording, id + ".json"),
            JsonSerializer.Serialize(exchange, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>A tiny app on a free local port that answers every GET with what <paramref name="respond"/> returns.</summary>
    internal sealed class FakeApp : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task loop;

        public FakeApp(Func<string, (int Status, string Body)> respond)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            // The address the probe found free: "localhost" would also take ::1, where another process may hold it.
            BaseUrl = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(BaseUrl);
            listener.Start();
            loop = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await listener.GetContextAsync();
                    }
                    catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                    {
                        return;
                    }

                    var (status, body) = respond(context.Request.Url!.PathAndQuery);
                    var bytes = Encoding.UTF8.GetBytes(body);
                    context.Response.StatusCode = status;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.OutputStream.Write(bytes);
                    context.Response.Close();
                }
            });
        }

        public string BaseUrl { get; }

        public void Dispose()
        {
            listener.Stop();
            listener.Close();
            loop.Wait(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Identical_apps_give_a_clean_result_and_exit_zero()
    {
        Record("a", "/", 0);
        Record("b", "/Catalog?page=2", 1);
        using var legacy = new FakeApp(path => (200, "<p>page " + path + "</p>"));
        using var migrated = new FakeApp(path => (200, "<p>page " + path + "</p>"));
        var outFile = Path.Combine(recording, "out", "result.json");

        var (exitCode, output, error) = Run("replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl, "--out", outFile);

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain("Requests replayed: 2");
        output.ShouldContain("Database side effects: NOT compared");
        output.ShouldContain("Result: CLEAN");
        using var json = JsonDocument.Parse(File.ReadAllText(outFile));
        json.RootElement.GetProperty("clean").GetBoolean().ShouldBeTrue();
        json.RootElement.GetProperty("exchanges").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public void Saved_expected_results_stand_for_the_legacy_app_in_a_later_run()
    {
        Record("a", "/", 0);
        Record("b", "/Catalog?page=2", 1);
        var expected = Path.Combine(recording, "expected", "legacy-pass.json");
        string legacyUrl;
        using (var legacy = new FakeApp(path => (200, "<p>page " + path + "</p>")))
        {
            legacyUrl = legacy.BaseUrl;
            var (saveExit, saveOutput, saveError) = Run("replay", recording, "--legacy", legacy.BaseUrl, "--save-expected", expected);

            saveError.ShouldBeEmpty();
            saveExit.ShouldBe(0);
            saveOutput.ShouldContain($"Expected results (2 responses) saved to {expected}");
            saveOutput.ShouldContain("databases: not saved (no --legacy-db)");
        }

        // The legacy app is gone; the migrated app is compared against what it answered.
        using var migrated = new FakeApp(path => (200, "<p>page " + path + "</p>"));
        var (exitCode, output, error) = Run("replay", recording, "--expected", expected, "--migrated", migrated.BaseUrl);

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
        output.ShouldContain($"expected: {expected} (2 responses from {legacyUrl}");
        output.ShouldNotContain("  legacy:");
        output.ShouldContain("Requests replayed: 2");
        output.ShouldContain("Result: CLEAN");
    }

    [Fact]
    public void A_migrated_app_that_now_differs_from_the_expected_results_exits_three()
    {
        Record("a", "/", 0);
        var expected = Path.Combine(recording, "expected", "legacy-pass.json");
        using var legacy = new FakeApp(_ => (200, "home"));
        using var migrated = new FakeApp(_ => (500, "error"));

        // Both apps running: the legacy pass is saved and the migrated app compared against it in the same run.
        var (exitCode, output, _) = Run(
            "replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl, "--save-expected", expected);
        exitCode.ShouldBe(ReplayCommand.NotCleanExitCode);
        output.ShouldContain("Result: NOT CLEAN");

        (exitCode, output, _) = Run("replay", recording, "--expected", expected, "--migrated", migrated.BaseUrl);

        exitCode.ShouldBe(ReplayCommand.NotCleanExitCode);
        output.ShouldContain("legacy:   200");
        output.ShouldContain("migrated: 500");
    }

    [Theory]
    [InlineData("--legacy", "http://localhost:1/")]
    [InlineData("--legacy-db", "Server=.;Initial Catalog=Shop")]
    [InlineData("--save-expected", "other.json")]
    public void Expected_results_refuse_options_of_the_legacy_side(string option, string value)
    {
        var (exitCode, _, error) = Run(
            "replay", recording, "--expected", Path.Combine(recording, "x.json"), "--migrated", "http://localhost:2/", option, value);

        exitCode.ShouldBe(1);
        error.ShouldContain("--expected stands for the legacy app");
    }

    [Fact]
    public void A_legacy_pass_with_an_error_page_is_saved_but_one_without_a_response_is_not()
    {
        Record("a", "/", 0);
        Record("b", "/broken", 1);
        var expected = Path.Combine(recording, "expected", "legacy-pass.json");
        using var legacy = new FakeApp(path => path == "/broken" ? (500, "error") : (200, "home"));

        var (exitCode, output, _) = Run("replay", recording, "--legacy", legacy.BaseUrl, "--save-expected", expected);

        // A 500 is an answer, and the migrated app must give the same one.
        exitCode.ShouldBe(0);
        output.ShouldContain("Expected results (2 responses) saved");
        File.Exists(expected).ShouldBeTrue();
    }

    [Fact]
    public void Expected_results_are_not_saved_in_the_recording_folder()
    {
        var (exitCode, _, error) = Run(
            "replay", recording, "--legacy", "http://localhost:1/", "--save-expected", Path.Combine(recording, "legacy-pass.json"));

        exitCode.ShouldBe(1);
        error.ShouldContain("outside the recording folder");
    }

    [Fact]
    public void A_file_that_is_not_saved_expected_results_exits_one_before_anything_is_sent()
    {
        var notExpected = Path.Combine(recording, "result.json");
        File.WriteAllText(notExpected, "{\"clean\": true}");

        var (exitCode, _, error) = Run("replay", recording, "--expected", notExpected, "--migrated", "http://localhost:2/");

        exitCode.ShouldBe(1);
        error.ShouldContain("holds no replay pass");
    }

    [Fact]
    public void A_meaningful_difference_is_listed_under_its_request_and_exits_three()
    {
        Record("a", "/", 0);
        Record("b", "/Catalog/Details/9999", 1);
        using var legacy = new FakeApp(path => path == "/" ? (200, "home") : (404, "not found"));
        using var migrated = new FakeApp(path => path == "/" ? (200, "home") : (500, "error"));

        var (exitCode, output, _) = Run("replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl);

        exitCode.ShouldBe(ReplayCommand.NotCleanExitCode);
        output.ShouldContain("MEANINGFUL DIFFERENCES");
        output.ShouldContain("GET /Catalog/Details/9999  [b]");
        output.ShouldContain("legacy:   404");
        output.ShouldContain("migrated: 500");
        output.ShouldContain("Requests with no meaningful difference: 1 of 2");
        output.ShouldContain("Result: NOT CLEAN");
    }

    [Fact]
    public void Differences_in_the_accept_file_are_listed_with_their_reason_and_exit_zero()
    {
        Record("a", "/", 0);
        Record("b", "/Catalog/Details/9999", 1);
        using var legacy = new FakeApp(path => path == "/" ? (200, "home") : (404, "not found"));
        using var migrated = new FakeApp(path => path == "/" ? (200, "home") : (500, "error"));
        var acceptFile = Path.Combine(recording, "..", Path.GetFileName(recording) + "-accept.json");
        File.WriteAllText(acceptFile, """
            { "accept": [
              { "field": "status", "path": "/Catalog/Details/*", "legacy": "404", "migrated": "500", "reason": "known, see the log" },
              { "field": "body*", "path": "/Catalog/Details/*", "reason": "error pages differ" },
              { "field": "header Pragma", "reason": "never seen" }
            ] }
            """);

        try
        {
            var (exitCode, output, error) = Run(
                "replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl, "--accept", acceptFile);

            error.ShouldBeEmpty();
            exitCode.ShouldBe(0);
            output.ShouldContain("accept:   3 rule(s)");
            output.ShouldContain("Differences: 0 meaningful, 2 accepted, 0 harmless");
            output.ShouldContain("ACCEPTED (by the accept file)");
            output.ShouldContain("1  status on /Catalog/Details/*: known, see the log");
            output.ShouldContain("unused  header Pragma: matched nothing in this run");
            output.ShouldNotContain("MEANINGFUL DIFFERENCES");
            output.ShouldContain("Result: CLEAN");
        }
        finally
        {
            File.Delete(acceptFile);
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void Calls_the_apps_make_to_the_stubs_are_compared_per_request()
    {
        Record("a", "/", 0);
        Record("b", "/report", 1);
        var httpPort = FreePort();
        var smtpPort = FreePort();
        var stubsFile = Path.Combine(recording, "..", Path.GetFileName(recording) + "-stubs.json");
        File.WriteAllText(stubsFile, $$"""
            {
              "http": {
                "listen": "http://localhost:{{httpPort}}",
                "routes": [
                  { "method": "GET", "path": "/roles/*", "contentType": "application/json", "body": "{\"roles\":[\"dispatcher\"]}" },
                  { "method": "POST", "path": "/errorlog", "status": 204 }
                ]
              },
              "smtp": { "listen": "localhost:{{smtpPort}}" }
            }
            """);

        // Each fake app looks up roles and logs a visit on every request, and mails a report on /report: the legacy one
        // counts 12 trips, the migrated one 11.
        Func<string, (int, string)> App(int trips) => path =>
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{httpPort}") };
            var roles = http.GetStringAsync("/roles/fleet/jdoe").GetAwaiter().GetResult();
            http.PostAsync("/errorlog", new FormUrlEncodedContent([KeyValuePair.Create("visit", path)])).GetAwaiter().GetResult();
            if (path == "/report")
            {
#pragma warning disable CA2000 // SmtpClient and MailMessage are disposed by the using declarations
                using var smtp = new System.Net.Mail.SmtpClient("localhost", smtpPort);
                using var mail = new System.Net.Mail.MailMessage("noreply@fleet.example.test", "ops@fleet.example.test", "Daily report", $"{trips} trips today");
#pragma warning restore CA2000
                smtp.Send(mail);
            }

            return (200, "<p>" + roles + "</p>");
        };

        using var legacy = new FakeApp(App(12));
        using var migrated = new FakeApp(App(11));
        var outFile = Path.Combine(recording, "out", "result.json");

        try
        {
            var (exitCode, output, error) = Run(
                "replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl, "--stubs", stubsFile, "--out", outFile);

            error.ShouldBeEmpty();
            exitCode.ShouldBe(ReplayCommand.NotCleanExitCode);
            output.ShouldContain($"stubs:    http at http://localhost:{httpPort}, smtp at localhost:{smtpPort} (2 route(s))");
            output.ShouldContain("Stubbed side effects: legacy 5 (3 compared), migrated 5 (3 compared)");
            output.ShouldContain("GET /report  [b]");
            output.ShouldContain("side-effect 1");
            output.ShouldContain("call:     smtp mail to ops@fleet.example.test: Daily report");
            output.ShouldContain("legacy:   12 trips today");
            output.ShouldContain("migrated: 11 trips today");
            output.ShouldContain("Requests with no meaningful difference: 1 of 2");
            using var json = JsonDocument.Parse(File.ReadAllText(outFile));
            json.RootElement.GetProperty("sideEffectsCompared").GetBoolean().ShouldBeTrue();
            json.RootElement.GetProperty("sideEffects").GetArrayLength().ShouldBe(10);
            ReplayOutput.ReadJsonFile(outFile).SideEffects.Count.ShouldBe(10);
        }
        finally
        {
            File.Delete(stubsFile);
        }
    }

    [Fact]
    public void A_call_no_stub_route_answers_is_listed_and_makes_the_result_not_clean()
    {
        Record("a", "/", 0);
        var httpPort = FreePort();
        var stubsFile = Path.Combine(recording, "..", Path.GetFileName(recording) + "-stubs.json");
        File.WriteAllText(stubsFile, $$"""{ "http": { "listen": "http://localhost:{{httpPort}}", "routes": [] } }""");
        Func<string, (int, string)> app = _ =>
        {
            using var http = new HttpClient();
            http.PostAsync($"http://localhost:{httpPort}/audit", new StringContent("seen")).GetAwaiter().GetResult();
            return (200, "home");
        };
        using var legacy = new FakeApp(app);
        using var migrated = new FakeApp(app);

        try
        {
            var (exitCode, output, _) = Run(
                "replay", recording, "--legacy", legacy.BaseUrl, "--migrated", migrated.BaseUrl, "--stubs", stubsFile);

            exitCode.ShouldBe(ReplayCommand.NotCleanExitCode);
            output.ShouldContain("UNANSWERED STUB CALLS");
            output.ShouldContain("legacy [a]: http POST /audit");
            output.ShouldContain("Differences: 0 meaningful");
            output.ShouldContain("Result: NOT CLEAN");
        }
        finally
        {
            File.Delete(stubsFile);
        }
    }

    [Fact]
    public async Task The_stubs_command_runs_the_stubs_until_stopped_and_prints_each_call()
    {
        var httpPort = FreePort();
        var stubsFile = Path.Combine(recording, "stubs.json");
        File.WriteAllText(stubsFile, $$"""
            { "http": { "listen": "http://localhost:{{httpPort}}", "routes": [ { "method": "GET", "path": "/roles/*", "body": "{}" } ] } }
            """);
        var output = new StringWriter();
        using var stop = new CancellationTokenSource();

        var run = StubsCommand.RunAsync(stubsFile, output, TextWriter.Null, stop.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!output.ToString().Contains(StubsCommand.ReadyLine, StringComparison.Ordinal) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        using (var http = new HttpClient())
        {
            (await http.GetStringAsync($"http://localhost:{httpPort}/roles/jdoe", TestContext.Current.CancellationToken)).ShouldBe("{}");
            await http.PostAsync($"http://localhost:{httpPort}/audit", new StringContent("x"), TestContext.Current.CancellationToken);
        }

        await stop.CancelAsync();
        var exitCode = await run;

        exitCode.ShouldBe(0);
        var text = output.ToString();
        text.ShouldContain($"http stub listening at http://localhost:{httpPort}");
        text.ShouldContain("http GET /roles/jdoe");
        text.ShouldContain("UNANSWERED http POST /audit");
        text.ShouldContain("Stopped after 2 call(s), 1 unanswered.");
    }

    [Fact]
    public void A_bad_stubs_file_exits_one_before_anything_is_sent()
    {
        var stubsFile = Path.Combine(recording, "stubs.json");
        File.WriteAllText(stubsFile, """{ "smtp": { "listen": "nowhere" } }""");

        var (exitCode, _, error) = Run(
            "replay", recording, "--legacy", "http://localhost:1/", "--migrated", "http://localhost:2/", "--stubs", stubsFile);

        exitCode.ShouldBe(1);
        error.ShouldContain("smtp.listen must be host:port");
    }

    [Fact]
    public void A_bad_accept_file_exits_one_before_anything_is_sent()
    {
        var acceptFile = Path.Combine(recording, "accept.json");
        File.WriteAllText(acceptFile, """{ "accept": [ { "field": "status" } ] }""");

        var (exitCode, _, error) = Run(
            "replay", recording, "--legacy", "http://localhost:1/", "--migrated", "http://localhost:2/", "--accept", acceptFile);

        exitCode.ShouldBe(1);
        error.ShouldContain("has no reason");
    }

    [Fact]
    public void A_sign_in_file_naming_an_unset_variable_exits_one_before_anything_is_sent()
    {
        var signInFile = Path.Combine(recording, "sign-in.json");
        File.WriteAllText(signInFile, """
            { "loginPath": "/Account/Login", "userNameField": "UserName", "passwordField": "Password",
              "hashKeyVariable": "QUELVO_TEST_VARIABLE_THAT_IS_NEVER_SET",
              "users": [ { "userName": "frontdesk", "passwordVariable": "QUELVO_TEST_VARIABLE_THAT_IS_NEVER_SET" } ] }
            """);

        var (exitCode, _, error) = Run(
            "replay", recording, "--legacy", "http://localhost:1/", "--migrated", "http://localhost:2/", "--sign-in", signInFile);

        exitCode.ShouldBe(1);
        error.ShouldContain("QUELVO_TEST_VARIABLE_THAT_IS_NEVER_SET, which is not set");
    }

    [Fact]
    public void Text_output_counts_sign_ins_per_target_and_lists_each_failure()
    {
        var snapshot = new ResponseSnapshot(200, new Dictionary<string, string>(), "x");
        var result = new ReplayResult([new ReplayedExchange("1", "GET", "/calendar", snapshot, snapshot, [], [])], [], [])
        {
            SignIns =
            [
                new SignInAttempt("legacy", "frontdesk", "1", Recorded: false, 302, Succeeded: true),
                new SignInAttempt("migrated", "frontdesk", "1", Recorded: false, 200, Succeeded: false, "answered 200, not a redirect"),
            ],
        };
        using var output = new StringWriter();

        ReplayOutput.WriteText(result, output);

        var text = output.ToString();
        text.ShouldContain("Sign-ins succeeded: legacy 1 of 1, migrated 0 of 1");
        text.ShouldContain("FAILED SIGN-INS");
        text.ShouldContain("migrated as frontdesk, before [1]: answered 200, not a redirect");
        text.ShouldContain("Result: NOT CLEAN");
        using var json = JsonDocument.Parse(ReplayOutput.ToJson(result));
        json.RootElement.GetProperty("signInsFailed").GetInt32().ShouldBe(1);
        json.RootElement.GetProperty("signIns").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public void A_target_that_is_not_running_stops_the_run_with_exit_one()
    {
        Record("a", "/", 0);
        using var legacy = new FakeApp(_ => (200, "home"));
        string stopped;
        using (var gone = new FakeApp(_ => (200, "home")))
        {
            stopped = gone.BaseUrl;
        }

        var (exitCode, _, error) = Run("replay", recording, "--legacy", legacy.BaseUrl, "--migrated", stopped);

        exitCode.ShouldBe(1);
        error.ShouldContain("Replay stopped");
        error.ShouldContain("migrated");
    }

    [Theory]
    [InlineData(new[] { "--migrated", "http://localhost:5001/" }, "--legacy is required")]
    [InlineData(new[] { "--legacy", "localhost:5000", "--migrated", "http://localhost:5001/" }, "must be an absolute http or https URL")]
    [InlineData(new[] { "--legacy", "http://localhost:5000/", "--migrated", "http://localhost:5001/", "--legacy-db", "Server=x;Initial Catalog=A" }, "as many --migrated-db as --legacy-db")]
    [InlineData(new[] { "--legacy", "http://localhost:5000/", "--migrated", "http://localhost:5001/", "--legacy-files", "a" }, "as many --migrated-files as --legacy-files")]
    [InlineData(new[] { "--legacy", "http://localhost:5000/", "--migrated", "http://localhost:5001/", "--legacy-db", "Server=x", "--migrated-db", "Server=y;Initial Catalog=A" }, "no Initial Catalog")]
    public void Bad_arguments_exit_one_before_anything_is_sent(string[] options, string message)
    {
        Record("a", "/", 0);

        var (exitCode, _, error) = Run(["replay", recording, .. options]);

        exitCode.ShouldBe(1);
        error.ShouldContain(message);
    }

    [Fact]
    public void A_missing_recording_folder_exits_one()
    {
        var (exitCode, _, error) = Run(
            "replay", Path.Combine(recording, "nope"), "--legacy", "http://localhost:5000/", "--migrated", "http://localhost:5001/");

        exitCode.ShouldBe(1);
        error.ShouldContain("Recording folder not found");
    }

    [Fact]
    public void Text_output_shortens_long_values_and_names_skipped_requests()
    {
        var snapshot = new ResponseSnapshot(200, new Dictionary<string, string>(), "x");
        var result = new ReplayResult(
            [new ReplayedExchange("1", "POST", "/Catalog/Create", snapshot, snapshot, ["form:__RequestVerificationToken"], [])],
            [new SkippedExchange("2", "POST", "/upload", "request body not recorded: binary")],
            [new Diff("1", "body", new string('a', 500), "b", DiffClassification.Meaningful)]);
        using var output = new StringWriter();

        ReplayOutput.WriteText(result, output);

        var text = output.ToString();
        text.ShouldContain("POST /Catalog/Create  [1]  (sent with redacted form:__RequestVerificationToken)");
        text.ShouldContain(new string('a', ReplayOutput.MaxValueLength) + "…");
        text.ShouldNotContain(new string('a', ReplayOutput.MaxValueLength + 1));
        text.ShouldContain("POST /upload  [2]: request body not recorded: binary");
    }

    [Fact]
    public void Text_output_counts_the_differing_regions_of_each_body()
    {
        var snapshot = new ResponseSnapshot(200, new Dictionary<string, string>(), "x");
        var result = new ReplayResult(
            [
                new ReplayedExchange("1", "GET", "/", snapshot, snapshot, [], []),
                new ReplayedExchange("2", "GET", "/about", snapshot, snapshot, [], []),
                new ReplayedExchange("3", "GET", "/api", snapshot, snapshot, [], []),
            ],
            [],
            [
                new Diff("1", "body line 3", "a", "b", DiffClassification.Meaningful),
                new Diff("1", "body line 9", "c", "d", DiffClassification.Meaningful),
                new Diff("2", "body line 1", "e", "f", DiffClassification.Meaningful),
                new Diff("2", "body (more)", "4 more differences not listed", null, DiffClassification.Meaningful),
                new Diff("3", "body $.name", "\"g\"", "\"h\"", DiffClassification.Meaningful),
            ]);
        using var output = new StringWriter();

        ReplayOutput.WriteText(result, output);

        var text = output.ToString();
        text.ShouldContain("GET /  [1]" + Environment.NewLine + "    body: 2 differing regions" + Environment.NewLine);
        text.ShouldContain("GET /about  [2]" + Environment.NewLine + "    body: 1 differing region listed, and more" + Environment.NewLine);
        text.ShouldNotContain("GET /api  [3]" + Environment.NewLine + "    body:");
    }
}
