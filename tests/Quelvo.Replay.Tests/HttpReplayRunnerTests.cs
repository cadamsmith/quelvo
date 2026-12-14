using System.Net;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

public class HttpReplayRunnerTests
{
    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    /// <summary>A fake app per host: answers with whatever the test's function returns and remembers every request.</summary>
    private sealed class FakeApps(Func<string, HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Host, HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var host = request.RequestUri!.Host;
            Requests.Add((host, request, body));
            return respond(host, request, body);
        }
    }

    private sealed class CountingResetter : IStateResetter
    {
        public List<string> Calls { get; } = [];

        public Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default)
        {
            Calls.Add(target.Name);
            return Task.CompletedTask;
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode status = HttpStatusCode.OK, string type = "text/html") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    private static RecordedExchange Get(string id, string path) =>
        new() { Id = id, Request = { Method = "GET", PathAndQuery = path } };

    private static (HttpReplayRunner Runner, FakeApps Apps, CountingResetter Resetter) Create(
        Func<string, HttpRequestMessage, string?, HttpResponseMessage> respond)
    {
        var apps = new FakeApps(respond);
        var resetter = new CountingResetter();
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), resetter, () => apps);
        return (runner, apps, resetter);
    }

    [Fact]
    public async Task Identical_responses_give_a_clean_result()
    {
        var (runner, apps, _) = Create((_, request, _) => Text("page " + request.RequestUri!.PathAndQuery));

        var result = await runner.RunAsync(
            [Get("1", "/"), Get("2", "/Catalog?page=2")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Clean.ShouldBeTrue();
        result.Diffs.ShouldBeEmpty();
        result.RequestsReplayed.ShouldBe(2);
        result.Exchanges[1].Legacy.Body.ShouldBe("page /Catalog?page=2");
        result.Exchanges[1].Migrated.Headers["Content-Type"].ShouldStartWith("text/html");
        apps.Requests.Select(r => r.Request.RequestUri!.ToString()).ShouldBe(
        [
            "http://legacy.test/", "http://legacy.test/Catalog?page=2",
            "http://migrated.test/", "http://migrated.test/Catalog?page=2",
        ]);
    }

    [Fact]
    public async Task Each_target_gets_a_full_pass_after_its_own_reset()
    {
        var order = new List<string>();
        var apps = new FakeApps((host, _, _) =>
        {
            order.Add("request " + host);
            return Text("ok");
        });
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new LoggingResetter(order), () => apps);

        await runner.RunAsync([Get("1", "/a"), Get("2", "/b")], Legacy, Migrated, TestContext.Current.CancellationToken);

        order.ShouldBe(
        [
            "reset legacy", "request legacy.test", "request legacy.test",
            "reset migrated", "request migrated.test", "request migrated.test",
        ]);
    }

    [Fact]
    public async Task Each_targets_databases_are_read_after_its_pass_and_compared()
    {
        var order = new List<string>();
        var apps = new FakeApps((host, _, _) =>
        {
            order.Add("request " + host);
            return Text("ok");
        });
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new LoggingResetter(order), () => apps)
        {
            DatabaseCapture = new LoggingCapture(order),
        };

        var result = await runner.RunAsync([Get("1", "/a")], Legacy, Migrated, TestContext.Current.CancellationToken);

        order.ShouldBe(
        [
            "reset legacy", "request legacy.test", "capture legacy",
            "reset migrated", "request migrated.test", "capture migrated",
        ]);
        result.DatabaseCompared.ShouldBeTrue();
        result.Clean.ShouldBeFalse();
        result.Diffs.Single().ShouldBe(new Diff(
            ReplayResult.DatabaseExchangeId, "db app.dbo.Orders [Id=1] Total", "10.00", "12.00", DiffClassification.Meaningful));
    }

    [Fact]
    public async Task Without_a_capture_the_database_is_not_compared()
    {
        var (runner, _, _) = Create((_, _, _) => Text("ok"));

        var result = await runner.RunAsync([Get("1", "/")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.DatabaseCompared.ShouldBeFalse();
        result.Clean.ShouldBeTrue();
    }

    /// <summary>Logs each capture; the migrated pass leaves a different order total.</summary>
    private sealed class LoggingCapture(List<string> log) : IDatabaseStateCapture
    {
        public Task<DatabaseState> CaptureAsync(ReplayTarget target, CancellationToken cancellationToken = default)
        {
            log.Add("capture " + target.Name);
            var total = target.Name == "legacy" ? "10.00" : "12.00";
            var orders = new TableContents("dbo.Orders", ["Id", "Total"], ["Id"], [["1", total]], []);
            return Task.FromResult(new DatabaseState([new DatabaseContents("app", [orders])]));
        }
    }

    private sealed class LoggingResetter(List<string> log) : IStateResetter
    {
        public Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default)
        {
            log.Add("reset " + target.Name);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Status_and_body_changes_are_meaningful_and_noise_is_harmless()
    {
        var (runner, _, _) = Create((host, request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/missing" => host == "legacy.test" ? Text("gone", HttpStatusCode.NotFound) : Text("gone"),
            "/api/item" => Text(host == "legacy.test" ? "{\"Name\":\"A\"}" : "{\"name\":\"A\"}", type: "application/json"),
            _ => Text($"at {DateTimeOffset.UtcNow.AddSeconds(host == "legacy.test" ? -2 : 0):yyyy-MM-dd'T'HH:mm:ss.fff}Z"),
        });

        var result = await runner.RunAsync(
            [Get("1", "/missing"), Get("2", "/api/item"), Get("3", "/clock")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Clean.ShouldBeFalse();
        result.Diffs.Select(d => (d.ExchangeId, d.Field, d.Classification)).ShouldBe(
        [
            ("1", "status", DiffClassification.Meaningful),
            ("2", "body $.Name (name)", DiffClassification.Meaningful),
            ("3", "body", DiffClassification.Harmless),
        ]);
    }

    [Fact]
    public async Task Redirects_are_compared_not_followed()
    {
        var (runner, apps, _) = Create((host, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(host == "legacy.test" ? "/Catalog" : "/Home", UriKind.Relative);
            return response;
        });

        var result = await runner.RunAsync([Post("1", "/Catalog/Create", "Name=Mug")], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Count.ShouldBe(2);
        result.Exchanges[0].Legacy.StatusCode.ShouldBe(302);
        result.Exchanges[0].Legacy.Headers["Location"].ShouldBe("/Catalog");
        result.Exchanges[0].Migrated.Headers["Location"].ShouldBe("/Home");
    }

    [Fact]
    public void The_default_handler_follows_no_redirects_and_keeps_no_cookies()
    {
        using var handler = (SocketsHttpHandler)HttpReplayRunner.CreateDefaultHandler();

        handler.AllowAutoRedirect.ShouldBeFalse();
        handler.UseCookies.ShouldBeFalse();
        handler.AutomaticDecompression.ShouldBe(DecompressionMethods.All);
    }

    private static RecordedExchange Post(string id, string path, string form)
    {
        var exchange = new RecordedExchange { Id = id, Request = { Method = "POST", PathAndQuery = path, Body = form } };
        exchange.Request.BodyBytes = form.Length;
        exchange.Request.Headers["Content-Type"] = "application/x-www-form-urlencoded; charset=utf-8";
        return exchange;
    }

    [Fact]
    public async Task Requests_are_sent_as_recorded_without_redacted_or_connection_headers()
    {
        var (runner, apps, _) = Create((_, _, _) => Text("ok"));
        var post = Post("1", "/Account/Login?returnUrl=%2F", "UserName=ada&Password=%5BREDACTED%5D");
        post.Request.Headers["Host"] = "recorded-host:8080";
        post.Request.Headers["Content-Length"] = "42";
        post.Request.Headers["Accept-Encoding"] = "gzip";
        post.Request.Headers["Authorization"] = HttpReplayRunner.RedactedValue;
        post.Request.Headers["Accept-Language"] = "en-US";
        post.Request.Redacted.Add("form:Password");
        post.Request.Redacted.Add("header:Authorization");

        var result = await runner.RunAsync([post], Legacy, Migrated, TestContext.Current.CancellationToken);

        var (host, request, body) = apps.Requests[0];
        host.ShouldBe("legacy.test");
        request.Method.ShouldBe(HttpMethod.Post);
        request.RequestUri!.PathAndQuery.ShouldBe("/Account/Login?returnUrl=%2F");
        body.ShouldBe("UserName=ada&Password=%5BREDACTED%5D");
        request.Content!.Headers.ContentType!.ToString().ShouldBe("application/x-www-form-urlencoded; charset=utf-8");
        request.Headers.Contains("Authorization").ShouldBeFalse();
        request.Headers.Contains("Accept-Encoding").ShouldBeFalse();
        request.Headers.Host.ShouldBeNull();
        request.Headers.AcceptLanguage.ToString().ShouldBe("en-US");
        result.RequestsWithRedactedInput.ShouldBe(1);
        result.Exchanges[0].Redacted.ShouldBe(["form:Password", "header:Authorization"]);
    }

    [Fact]
    public async Task A_base_path_is_kept()
    {
        var (runner, apps, _) = Create((_, _, _) => Text("ok"));
        var legacy = new ReplayTarget("legacy", new Uri("http://legacy.test/shop"));
        var migrated = new ReplayTarget("migrated", new Uri("http://migrated.test/shop/"));

        await runner.RunAsync([Get("1", "/Catalog")], legacy, migrated, TestContext.Current.CancellationToken);

        apps.Requests.Select(r => r.Request.RequestUri!.ToString())
            .ShouldBe(["http://legacy.test/shop/Catalog", "http://migrated.test/shop/Catalog"]);
    }

    [Fact]
    public async Task Requests_whose_body_was_not_recorded_in_full_are_skipped_and_listed()
    {
        var (runner, apps, _) = Create((_, _, _) => Text("ok"));
        var upload = new RecordedExchange { Id = "upload", Request = { Method = "POST", PathAndQuery = "/Pic/Upload" } };
        upload.Request.BodyBytes = 5000;
        upload.Request.BodyOmitted = "no field scrubber for this content type";
        var big = Post("big", "/Catalog/Import", "Name=part");
        big.Request.BodyTruncated = true;

        var result = await runner.RunAsync([Get("1", "/"), upload, big], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.RequestsReplayed.ShouldBe(1);
        apps.Requests.Count.ShouldBe(2);
        result.Skipped.Select(s => (s.ExchangeId, s.PathAndQuery, s.Reason)).ShouldBe(
        [
            ("upload", "/Pic/Upload", "request body not recorded: no field scrubber for this content type"),
            ("big", "/Catalog/Import", "request body recorded only in part"),
        ]);
    }

    [Fact]
    public async Task Requests_with_an_unusable_path_or_method_are_skipped()
    {
        var (runner, apps, _) = Create((_, _, _) => Text("ok"));
        var redactedPath = Get("path", "[REDACTED]?q=1");
        var badMethod = Get("method", "/");
        badMethod.Request.Method = "GET /";

        var result = await runner.RunAsync([redactedPath, badMethod], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.ShouldBeEmpty();
        result.Skipped.Select(s => s.ExchangeId).ShouldBe(["path", "method"]);
        result.Skipped[0].Reason.ShouldBe("request path not recorded");
        result.Skipped[1].Reason.ShouldBe("request method not usable");
    }

    [Fact]
    public async Task A_run_that_compared_nothing_is_not_clean()
    {
        var (runner, _, _) = Create((_, _, _) => Text("ok"));

        var result = await runner.RunAsync([Get("path", "[REDACTED]")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Diffs.ShouldBeEmpty();
        result.Clean.ShouldBeFalse();
    }

    [Fact]
    public async Task Non_text_bodies_are_kept_out_of_the_snapshot_and_a_difference_is_meaningful()
    {
        var (runner, _, _) = Create((host, _, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(host == "legacy.test" ? [1, 2, 3] : [4, 5, 6])
            {
                Headers = { ContentType = new("image/png") },
            },
        });

        var result = await runner.RunAsync([Get("1", "/logo.png")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Exchanges[0].Legacy.Body.ShouldBeNull();
        result.Exchanges[0].Legacy.BinaryLength.ShouldBe(3);
        result.Clean.ShouldBeFalse();
        result.Diffs.ShouldHaveSingleItem().Legacy.ShouldNotBeNull().ShouldStartWith("binary body differs");
    }

    // Legacy MVC 5 apps often serve xlsx as octet-stream, so the bytes decide, not the type (ADR 0070).
    [Theory]
    [InlineData(SpreadsheetTextTests.Xlsx)]
    [InlineData("application/octet-stream")]
    public async Task A_spreadsheet_download_is_compared_by_its_cells(string contentType)
    {
        var (runner, _, _) = Create((host, _, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(
                host == "legacy.test" ? SpreadsheetTextTests.SharedStyle() : SpreadsheetTextTests.InlineStyle())
            {
                Headers = { ContentType = new(contentType) },
            },
        });

        var result = await runner.RunAsync([Get("1", "/reports/export")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Exchanges[0].Legacy.Body.ShouldBeNull();
        result.Exchanges[0].Legacy.ContentText.ShouldNotBeNull().ShouldContain("Orders!A2\tAda Lovelace");
        result.Clean.ShouldBeTrue();
        result.Diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public async Task A_pdf_download_is_compared_by_its_text()
    {
        var (runner, _, _) = Create((host, _, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(PdfTextTests.Invoice(producer: host))
            {
                Headers = { ContentType = new("application/pdf") },
            },
        });

        var result = await runner.RunAsync([Get("1", "/invoices/1001.pdf")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Exchanges[0].Legacy.ContentText.ShouldNotBeNull().ShouldContain("Total 12.50");
        result.Clean.ShouldBeTrue();
        result.Diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public async Task Documents_without_text_are_compared_by_hash_not_called_equal()
    {
        var (runner, _, _) = Create((host, request, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.AbsolutePath == "/scan.pdf"
                ? (host == "legacy.test" ? PdfTextTests.Pdf("p", []) : PdfTextTests.Pdf("p", [], []))
                : SpreadsheetTextTests.Workbook([("S", host == "legacy.test" ? "" : "<row r=\"1\"><c r=\"A1\" s=\"2\"/></row>")]))
            {
                Headers = { ContentType = new("application/octet-stream") },
            },
        });

        var result = await runner.RunAsync(
            [Get("1", "/scan.pdf"), Get("2", "/charts.xlsx")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Exchanges.ShouldAllBe(e => e.Legacy.ContentText == null && e.Migrated.ContentText == null);
        result.Clean.ShouldBeFalse();
        result.Diffs.Count.ShouldBe(2);
        result.Diffs.ShouldAllBe(d => d.Classification == DiffClassification.Meaningful && d.Legacy!.StartsWith("binary body differs"));
    }

    [Fact]
    public async Task Identical_non_text_bodies_are_clean()
    {
        var (runner, _, _) = Create((_, _, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("image/png") } },
        });

        var result = await runner.RunAsync([Get("1", "/logo.png")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task A_later_failed_request_is_recorded_as_an_error()
    {
        var (runner, _, _) = Create((host, request, _) =>
            host == "migrated.test" && request.RequestUri!.AbsolutePath == "/crash"
                ? throw new HttpRequestException("connection reset")
                : Text("ok"));

        var result = await runner.RunAsync([Get("1", "/"), Get("2", "/crash")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.RequestsWithErrors.ShouldBe(1);
        result.Clean.ShouldBeFalse();
        result.Exchanges[1].Migrated.StatusCode.ShouldBe(0);
        result.Exchanges[1].Migrated.Error.ShouldBe("request failed: connection reset");
        result.Diffs.ShouldContain(d => d.ExchangeId == "2" && d.Field == "status" && d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public async Task A_target_that_does_not_answer_the_first_request_stops_the_run()
    {
        var (runner, _, _) = Create((host, _, _) =>
            host == "migrated.test" ? throw new HttpRequestException("connection refused") : Text("ok"));

        var ex = await Should.ThrowAsync<HttpRequestException>(() =>
            runner.RunAsync([Get("1", "/")], Legacy, Migrated, TestContext.Current.CancellationToken));

        ex.Message.ShouldContain("migrated (http://migrated.test/) did not answer the first replayed request");
    }

    [Fact]
    public async Task A_slow_request_is_recorded_as_a_timeout()
    {
        var apps = new SlowOnPath("/slow");
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => apps)
        {
            RequestTimeout = TimeSpan.FromMilliseconds(50),
        };

        var result = await runner.RunAsync([Get("1", "/"), Get("2", "/slow")], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Exchanges[1].Legacy.Error.ShouldBe("no response within 50 ms");
    }

    private sealed class SlowOnPath(string path) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == path)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Text("ok");
        }
    }

    private static RecordedExchange WithCookie(RecordedExchange exchange, string? sessionKey = null)
    {
        exchange.SessionKey = sessionKey;
        exchange.Request.Headers["Cookie"] = HttpReplayRunner.RedactedValue;
        exchange.Request.Redacted.Add("header:Cookie");
        return exchange;
    }

    private static HttpResponseMessage WithSetCookie(HttpResponseMessage response, string setCookie)
    {
        response.Headers.TryAddWithoutValidation("Set-Cookie", setCookie);
        return response;
    }

    private static string? SentCookie(HttpRequestMessage request) =>
        request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : null;

    [Fact]
    public async Task Cookies_a_target_sets_are_sent_back_on_requests_recorded_with_cookies()
    {
        var (runner, apps, _) = Create((host, request, _) => request.RequestUri!.AbsolutePath == "/start"
            ? WithSetCookie(Text("ok"), $"af={host.Split('.')[0]}-1; path=/; HttpOnly")
            : Text("ok"));

        await runner.RunAsync(
            [Get("1", "/start"), WithCookie(Get("2", "/next")), Get("3", "/anonymous")],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        var sent = apps.Requests.Select(r => (r.Host, r.Request.RequestUri!.AbsolutePath, Cookie: SentCookie(r.Request))).ToList();
        sent.ShouldBe(
        [
            ("legacy.test", "/start", null), ("legacy.test", "/next", "af=legacy-1"), ("legacy.test", "/anonymous", null),
            ("migrated.test", "/start", null), ("migrated.test", "/next", "af=migrated-1"), ("migrated.test", "/anonymous", null),
        ]);
    }

    [Fact]
    public async Task Each_recorded_session_keeps_its_own_cookies_and_no_pass_starts_with_any()
    {
        var count = 0;
        var (runner, apps, _) = Create((_, request, _) => request.RequestUri!.AbsolutePath == "/start"
            ? WithSetCookie(Text("ok"), $"s={++count}")
            : Text("ok"));

        await runner.RunAsync(
            [
                WithCookie(Get("1", "/next"), "a"),
                WithSessionKey(Get("2", "/start"), "a"),
                WithSessionKey(Get("3", "/start"), "b"),
                WithCookie(Get("4", "/next"), "a"),
                WithCookie(Get("5", "/next"), "b"),
            ],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Select(r => SentCookie(r.Request)).ShouldBe([null, null, null, "s=1", "s=2", null, null, null, "s=3", "s=4"]);
    }

    private static RecordedExchange WithSessionKey(RecordedExchange exchange, string sessionKey)
    {
        exchange.SessionKey = sessionKey;
        return exchange;
    }

    private const string Token = "__RequestVerificationToken";

    private static string FormPage(string token) =>
        $"""<form method="post"><input name="{Token}" type="hidden" value="{token}" /><input name="Name" /></form>""";

    private static RecordedExchange TokenPost(string id, string path, string form = $"Name=Mug&{Token}=%5BREDACTED%5D")
    {
        var post = WithCookie(Post(id, path, form));
        post.Request.Redacted.Add("form:" + Token);
        return post;
    }

    [Fact]
    public async Task A_redacted_antiforgery_token_is_replaced_with_the_one_each_target_gave_the_session()
    {
        var (runner, apps, _) = Create((host, request, _) => request.Method == HttpMethod.Get
            ? WithSetCookie(Text(FormPage(host == "legacy.test" ? "legacy+tok/=" : "migrated&amp;tok")), $"af-cookie={host}")
            : Text("saved"));

        var result = await runner.RunAsync(
            [Get("1", "/Catalog/Create"), TokenPost("2", "/Catalog/Create")], Legacy, Migrated, TestContext.Current.CancellationToken);

        var posts = apps.Requests.Where(r => r.Request.Method == HttpMethod.Post).ToList();
        posts.Select(r => r.Body).ShouldBe([$"Name=Mug&{Token}=legacy%2Btok%2F%3D", $"Name=Mug&{Token}=migrated%26tok"]);
        posts.Select(r => SentCookie(r.Request)).ShouldBe(["af-cookie=legacy.test", "af-cookie=migrated.test"]);
        result.Exchanges[1].Refreshed.ShouldBe(["form:" + Token]);
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie"]);
        result.RequestsWithRefreshedInput.ShouldBe(1);
    }

    [Fact]
    public async Task The_latest_token_is_used_and_tokens_stay_within_their_session()
    {
        var count = 0;
        var (runner, apps, _) = Create((_, request, _) => request.Method == HttpMethod.Get ? Text(FormPage($"t{++count}")) : Text("ok"));
        var formA = WithSessionKey(Get("1", "/Edit/1"), "a");
        var formB = WithSessionKey(Get("2", "/Edit/2"), "b");
        var formA2 = WithSessionKey(Get("3", "/Edit/1"), "a");
        var postA = WithSessionKey(TokenPost("4", "/Edit/1"), "a");
        var postB = WithSessionKey(TokenPost("5", "/Edit/2"), "b");

        await runner.RunAsync([formA, formB, formA2, postA, postB], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Where(r => r.Host == "legacy.test" && r.Request.Method == HttpMethod.Post).Select(r => r.Body)
            .ShouldBe([$"Name=Mug&{Token}=t3", $"Name=Mug&{Token}=t2"]);
    }

    [Fact]
    public async Task Without_a_page_holding_a_token_the_placeholder_is_sent_and_stays_redacted()
    {
        var (runner, apps, _) = Create((host, request, _) =>
            host == "migrated.test" && request.Method == HttpMethod.Get ? Text("<p>no form here</p>") : Text(FormPage("legacy-token")));

        var result = await runner.RunAsync(
            [Get("1", "/Catalog/Create"), TokenPost("2", "/Catalog/Create")], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Last().Body.ShouldBe($"Name=Mug&{Token}=%5BREDACTED%5D");
        result.Exchanges[1].Refreshed.ShouldBeEmpty();
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie", "form:" + Token]);
        result.RequestsWithRefreshedInput.ShouldBe(0);
    }

    [Fact]
    public async Task Only_redacted_values_of_fresh_fields_in_form_bodies_are_replaced()
    {
        var (runner, apps, _) = Create((_, request, _) => request.Method == HttpMethod.Get ? Text(FormPage("fresh")) : Text("ok"));
        var kept = TokenPost("2", "/a", $"{Token}=recorded-value&Password=%5BREDACTED%5D");
        var json = TokenPost("3", "/b", $"{{\"{Token}\":\"[REDACTED]\"}}");
        json.Request.Headers["Content-Type"] = "application/json";

        await runner.RunAsync([Get("1", "/form"), kept, json], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Where(r => r.Host == "legacy.test" && r.Request.Method == HttpMethod.Post).Select(r => r.Body)
            .ShouldBe([$"{Token}=recorded-value&Password=%5BREDACTED%5D", $"{{\"{Token}\":\"[REDACTED]\"}}"]);
    }

    [Fact]
    public async Task Cookies_survive_on_localhost_over_real_sockets()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var cookies = new List<string?>();
        var serving = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                var context = await listener.GetContextAsync();
                cookies.Add(context.Request.Headers["Cookie"]);
                if (context.Request.HttpMethod == "GET")
                {
                    context.Response.AppendHeader("Set-Cookie", "__RequestVerificationToken=c1; path=/; HttpOnly");
                }

                context.Response.ContentType = "text/html; charset=utf-8";
                var page = Encoding.UTF8.GetBytes(FormPage("f1"));
                await context.Response.OutputStream.WriteAsync(page);
                context.Response.Close();
            }
        }, TestContext.Current.CancellationToken);

        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter());
        var result = await runner.RunAsync(
            [Get("1", "/Catalog/Create"), TokenPost("2", "/Catalog/Create")],
            new ReplayTarget("legacy", new Uri($"http://localhost:{port}/legacy")),
            new ReplayTarget("migrated", new Uri($"http://localhost:{port}/migrated")),
            TestContext.Current.CancellationToken);
        await serving;

        cookies.ShouldBe([null, "__RequestVerificationToken=c1", null, "__RequestVerificationToken=c1"]);
        result.Exchanges[1].Refreshed.ShouldBe(["form:" + Token]);
    }

    [Fact]
    public async Task Replays_over_real_sockets_with_the_default_handler()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var serving = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var context = await listener.GetContextAsync();
                var legacy = context.Request.Url!.AbsolutePath.StartsWith("/legacy/", StringComparison.Ordinal);
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = legacy ? "/legacy/Catalog" : "/migrated/Home";
                context.Response.AppendHeader("Set-Cookie", "s=1");
                context.Response.Close();
            }
        }, TestContext.Current.CancellationToken);

        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter());
        var result = await runner.RunAsync(
            [Post("1", "/Catalog/Create", "Name=Mug")],
            new ReplayTarget("legacy", new Uri($"http://127.0.0.1:{port}/legacy")),
            new ReplayTarget("migrated", new Uri($"http://127.0.0.1:{port}/migrated")),
            TestContext.Current.CancellationToken);
        await serving;

        result.Exchanges[0].Legacy.StatusCode.ShouldBe(302);
        result.Exchanges[0].Legacy.Headers["Location"].ShouldBe("/legacy/Catalog");
        result.Exchanges[0].Migrated.Headers["Location"].ShouldBe("/migrated/Home");
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void A_body_with_no_content_type_is_text_when_it_reads_as_UTF_8()
    {
        // Bonobo's error page: System.Web sent it with no Content-Type after Application_Error cleared the response.
        var page = Encoding.UTF8.GetBytes("<!DOCTYPE html>\r\n<html><body>404 Page Not Found \u00a9 Jakub Chodounsk\u00fd</body></html>\n");

        HttpReplayRunner.DecodeBody(null, page).ShouldBe(Encoding.UTF8.GetString(page));
    }

    [Theory]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x00, 0x01 })] // a NUL
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14 })] // a control character
    [InlineData(new byte[] { 0x41, 0xC3, 0x28 })] // invalid UTF-8
    public void A_body_with_no_content_type_that_is_not_text_stays_binary(byte[] bytes)
    {
        HttpReplayRunner.DecodeBody(null, bytes).ShouldBeNull();
    }

    [Fact]
    public void A_declared_type_still_decides()
    {
        var text = Encoding.UTF8.GetBytes("hello");

        HttpReplayRunner.DecodeBody(new System.Net.Http.Headers.MediaTypeHeaderValue("image/png"), text).ShouldBeNull();
        HttpReplayRunner.DecodeBody(new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain"), text).ShouldBe("hello");
    }
}
