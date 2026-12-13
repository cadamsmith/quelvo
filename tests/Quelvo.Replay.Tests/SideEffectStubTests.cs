using System.Net;
using System.Net.Mail;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

public class SideEffectStubTests
{
    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---- the stubs file ----

    [Fact]
    public void Reads_are_not_compared_by_default_and_writes_are()
    {
        var profile = StubProfile.Parse("""
            {
              "http": {
                "listen": "http://localhost:9101",
                "routes": [
                  { "method": "GET", "path": "/roles/*", "body": "{}" },
                  { "method": "post", "path": "/errorlog", "status": 204 },
                  { "path": "/layout/*" },
                  { "method": "GET", "path": "/audit", "compare": true }
                ]
              },
              "smtp": { "listen": "localhost:2525" }
            }
            """);

        var routes = profile.Http!.Routes;
        routes.Select(r => r.Compare).ShouldBe([null, null, null, true]);
        routes[0].Compares("GET").ShouldBeFalse();
        routes[1].Compares("POST").ShouldBeTrue();
        routes[2].Compares("HEAD").ShouldBeFalse();
        routes[2].Compares("PUT").ShouldBeTrue();
        routes[3].Compares("GET").ShouldBeTrue();
        routes[1].Method.ShouldBe("POST");
        routes[1].Status.ShouldBe(204);
        routes[2].Method.ShouldBeNull();
        profile.Smtp.ShouldBe(new SmtpStubSettings("localhost", 2525));
    }

    [Theory]
    [InlineData("""{ }""", "names no stub")]
    [InlineData("""{ "http": { "listen": "https://localhost:9101" } }""", "http.listen must be an http URL")]
    [InlineData("""{ "http": { "listen": "http://localhost:9101", "routes": [ { "path": "roles" } ] } }""", "needs a path starting with /")]
    [InlineData("""{ "http": { "listen": "http://localhost:9101", "routes": [ { "path": "/a", "body": "x", "bodyFile": "y" } ] } }""", "both body and bodyFile")]
    [InlineData("""{ "smtp": { "listen": "2525" } }""", "smtp.listen must be host:port")]
    public void A_bad_stubs_file_says_what_is_wrong(string json, string message)
    {
        var ex = Should.Throw<InvalidDataException>(() => StubProfile.Parse(json));
        ex.Message.ShouldContain(message);
    }

    [Fact]
    public void A_route_path_matches_case_insensitively_with_stars()
    {
        var route = new StubRoute("GET", "/roles/applications/*/users/*", 200, null, "", new Dictionary<string, string>(), null);

        route.Matches("GET", "/Roles/applications/FLEET/users/jdoe").ShouldBeTrue();
        route.Matches("POST", "/roles/applications/FLEET/users/jdoe").ShouldBeFalse();
        route.Matches("GET", "/roles/applications/FLEET").ShouldBeFalse();
    }

    // ---- what a call is compared by ----

    [Fact]
    public void Form_bodies_and_queries_are_decoded_so_encoding_style_does_not_matter()
    {
        HttpStubServer.NormalizeBody("application/x-www-form-urlencoded", "message=Disk%2ffull&user=j+doe"u8.ToArray())
            .ShouldBe("message=Disk/full\nuser=j doe");
        HttpStubServer.NormalizeQuery("?q=a%2Fb&flag").ShouldBe("?q=a/b&flag");
    }

    [Fact]
    public void Json_bodies_compare_by_content_not_member_order_or_spacing()
    {
        var a = HttpStubServer.NormalizeBody("application/json; charset=utf-8", """{ "b": 1, "a": [ { "y": 2, "x": 1 } ] }"""u8.ToArray());
        var b = HttpStubServer.NormalizeBody("application/json", """{"a":[{"x":1,"y":2}],"b":1}"""u8.ToArray());

        a.ShouldBe(b);
    }

    [Fact]
    public void Secret_looking_values_are_redacted_before_a_call_is_logged()
    {
        HttpStubServer.NormalizeQuery("?api_key=abc123&user=jdoe").ShouldBe("?api_key=[REDACTED]&user=jdoe");
        HttpStubServer.NormalizeBody("application/x-www-form-urlencoded", "client_secret=s3&grant_type=client_credentials"u8.ToArray())
            .ShouldBe("client_secret=[REDACTED]\ngrant_type=client_credentials");
        HttpStubServer.NormalizeBody("application/json", """{ "user": "jdoe", "auth": { "accessToken": "t0k" } }"""u8.ToArray())
            .ShouldBe("""{"auth":{"accessToken":"[REDACTED]"},"user":"jdoe"}""");
    }

    [Fact]
    public void Binary_bodies_are_described_by_type_and_size()
    {
        HttpStubServer.NormalizeBody("application/octet-stream", [0, 1, 2]).ShouldBe("(3 bytes of application/octet-stream)");
    }

    // ---- the HTTP stub ----

    [Fact]
    public async Task The_http_stub_answers_from_its_routes_and_logs_every_call()
    {
        var settings = new HttpStubSettings(new Uri("http://localhost:0"),
        [
            new StubRoute("GET", "/roles/*", 200, "application/json", """{"roles":["dispatcher"]}""", new Dictionary<string, string>(), false),
            new StubRoute("POST", "/errorlog", 204, null, "", new Dictionary<string, string>(), true),
        ]);
        var log = new SideEffectLog();
        var stub = new HttpStubServer(settings);
        await stub.StartAsync(log, Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(stub.Address) };

            var roles = await client.GetStringAsync("/roles/FLEET?user=jdoe", Token);
            var posted = await client.PostAsync(
                "/errorlog", new FormUrlEncodedContent([KeyValuePair.Create("message", "boom")]), Token);
            var unmatched = await client.DeleteAsync("/cache", Token);

            roles.ShouldBe("""{"roles":["dispatcher"]}""");
            posted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            unmatched.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            log.Calls.Select(c => (c.Description, c.Content, c.Compared, c.Unmatched)).ShouldBe(
            [
                ("GET /roles/FLEET?user=jdoe", null, false, false),
                ("POST /errorlog", "message=boom", true, false),
                ("DELETE /cache", null, true, true),
            ]);
        }
        finally
        {
            await stub.StopAsync(Token);
        }
    }

    [Fact]
    public void A_stubs_file_route_can_name_a_soap_action()
    {
        var profile = StubProfile.Parse("""
            { "http": { "listen": "http://localhost:9101", "routes": [
              { "method": "POST", "path": "/shelves.svc", "soapAction": "\"urn:fenwick-shelves/IShelfService/CountItems\"" },
              { "method": "POST", "path": "/shelves.svc" } ] } }
            """);

        profile.Http!.Routes.Select(r => r.SoapAction).ShouldBe(["urn:fenwick-shelves/IShelfService/CountItems", null]);
    }

    [Theory]
    // SOAP 1.1: the header, quoted or not.
    [InlineData("\"urn:a/Op\"", "text/xml; charset=utf-8", "urn:a/Op")]
    [InlineData("urn:a/Op", null, "urn:a/Op")]
    // SOAP 1.2: the action parameter of the content type.
    [InlineData(null, "application/soap+xml; charset=utf-8; action=\"urn:a/Op\"", "urn:a/Op")]
    // No action, or an empty one (SOAP 1.1 allows SOAPAction: "").
    [InlineData(null, "text/xml", null)]
    [InlineData("\"\"", "text/xml", null)]
    public void The_soap_action_comes_from_the_header_or_the_content_type(string? header, string? contentType, string? expected)
    {
        StubRoute.RequestSoapAction(header, contentType).ShouldBe(expected);
    }

    [Fact]
    public async Task The_http_stub_answers_each_soap_operation_at_one_address_from_its_own_route()
    {
        var settings = new HttpStubSettings(new Uri("http://localhost:0"),
        [
            new StubRoute("POST", "/shelves.svc", 200, "text/xml", "<count>4</count>", new Dictionary<string, string>(), null, "urn:shelves/CountItems"),
            new StubRoute("POST", "/shelves.svc", 200, "text/xml", "<moved/>", new Dictionary<string, string>(), null, "urn:shelves/MoveItem"),
        ]);
        var log = new SideEffectLog();
        var stub = new HttpStubServer(settings);
        await stub.StartAsync(log, Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(stub.Address) };

            async Task<HttpResponseMessage> Call(string action)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/shelves.svc")
                {
                    Content = new StringContent("<Envelope/>", Encoding.UTF8, "text/xml"),
                };
                request.Headers.Add("SOAPAction", $"\"{action}\"");
                return await client.SendAsync(request, Token);
            }

            var count = await Call("urn:shelves/CountItems");
            var moved = await Call("urn:shelves/MoveItem");
            var unknown = await Call("urn:shelves/Remove");

            (await count.Content.ReadAsStringAsync(Token)).ShouldBe("<count>4</count>");
            (await moved.Content.ReadAsStringAsync(Token)).ShouldBe("<moved/>");
            unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            log.Calls.Select(c => (c.Description, c.Unmatched)).ShouldBe(
            [
                ("POST /shelves.svc (SOAPAction urn:shelves/CountItems)", false),
                ("POST /shelves.svc (SOAPAction urn:shelves/MoveItem)", false),
                ("POST /shelves.svc (SOAPAction urn:shelves/Remove)", true),
            ]);
        }
        finally
        {
            await stub.StopAsync(Token);
        }
    }

    // ---- the SMTP stub ----

    [Fact]
    public async Task The_smtp_stub_takes_a_mail_and_logs_what_it_says()
    {
        var log = new SideEffectLog();
        var stub = new SmtpStubServer(new SmtpStubSettings("localhost", 0));
        await stub.StartAsync(log, Token);
        try
        {
            var port = int.Parse(stub.Address.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            using var client = new SmtpClient("localhost", port);
            using var message = new MailMessage("noreply@fleet.example.test", "dispatch@fleet.example.test")
            {
                Subject = "Vehicle 12 is due for service",
                Body = "Vehicle 12 is due on 3 December.\r\n.A line that starts with a dot.\r\n",
                BodyEncoding = Encoding.UTF8,
            };
            message.CC.Add("garage@fleet.example.test");

            await client.SendMailAsync(message, Token);

            var call = log.Calls.ShouldHaveSingleItem();
            call.Stub.ShouldBe("smtp");
            call.Compared.ShouldBeTrue();
            call.Description.ShouldBe(
                "mail to dispatch@fleet.example.test, garage@fleet.example.test: Vehicle 12 is due for service");
            call.Content.ShouldBe("""
                envelope from: noreply@fleet.example.test
                envelope to: dispatch@fleet.example.test, garage@fleet.example.test
                From: noreply@fleet.example.test
                To: dispatch@fleet.example.test
                Cc: garage@fleet.example.test
                Subject: Vehicle 12 is due for service

                text:
                Vehicle 12 is due on 3 December.
                .A line that starts with a dot.
                """.ReplaceLineEndings("\n"));
        }
        finally
        {
            await stub.StopAsync(Token);
        }
    }

    // ---- comparing calls ----

    private static SideEffectCall Call(string target, string description, string? content = null, bool compared = true) =>
        new(target, "1", "http", description, content, compared, Unmatched: false);

    [Fact]
    public void Calls_compare_regardless_of_order_and_leave_out_uncompared_ones()
    {
        var engine = NormalizingDiffEngine.CreateDefault();

        var diffs = engine.CompareSideEffects(
            "1",
            [Call("legacy", "POST /a"), Call("legacy", "POST /b"), Call("legacy", "GET /roles", compared: false)],
            [Call("migrated", "POST /b"), Call("migrated", "POST /a")]);

        diffs.ShouldBeEmpty();
    }

    [Fact]
    public void A_call_only_one_side_made_is_meaningful_and_noise_is_harmless()
    {
        var engine = NormalizingDiffEngine.CreateDefault();

        var diffs = engine.CompareSideEffects(
            "1",
            [Call("legacy", "POST /errorlog", "id=0b0c6a2e-1111-4a4a-9a9a-000000000001")],
            [Call("migrated", "POST /errorlog", "id=0b0c6a2e-2222-4a4a-9a9a-000000000002"), Call("migrated", "POST /audit")]);

        diffs.Select(d => (d.Field, d.Classification)).ShouldBe(
        [
            ("side-effect 1", DiffClassification.Harmless),
            ("side-effect 2", DiffClassification.Meaningful),
        ]);
        diffs[1].Legacy.ShouldBeNull();
        diffs[1].Migrated.ShouldBe("http POST /audit");
    }

    // ---- the runner labels calls by pass and exchange ----

    private static RecordedExchange Get(string id, string path) =>
        new() { Id = id, Request = { Method = "GET", PathAndQuery = path } };

    /// <summary>Fake apps that, like a real app calling a stub, add to the log while they handle a request.</summary>
    private sealed class AppsThatCallOut(SideEffectLog log, Action<SideEffectLog, string, string> callOut) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            callOut(log, request.RequestUri!.Host.Split('.')[0], request.RequestUri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    private static HttpReplayRunner Runner(SideEffectLog log, Action<SideEffectLog, string, string> callOut, int settleMs = 20) =>
        new(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => new AppsThatCallOut(log, callOut))
        {
            SideEffects = log,
            SideEffectSettle = TimeSpan.FromMilliseconds(settleMs),
        };

    [Fact]
    public async Task Each_call_is_labelled_with_its_target_and_exchange_and_compared_per_exchange()
    {
        var log = new SideEffectLog();
        var runner = Runner(log, (l, app, path) =>
        {
            if (path == "/report")
            {
                l.Add("smtp", "mail to ops@example.test: Daily report", app == "legacy" ? "12 trips" : "11 trips", true, false);
            }
        });

        var result = await runner.RunAsync([Get("1", "/"), Get("2", "/report")], Legacy, Migrated, Token);

        result.SideEffectsCompared.ShouldBeTrue();
        result.SideEffects.Select(c => (c.Target, c.ExchangeId)).ShouldBe([("legacy", "2"), ("migrated", "2")]);
        var diff = result.Diffs.ShouldHaveSingleItem();
        diff.ExchangeId.ShouldBe("2");
        diff.Field.ShouldBe("side-effect 1");
        diff.Classification.ShouldBe(DiffClassification.Meaningful);
        result.Clean.ShouldBeFalse();
    }

    [Fact]
    public async Task Identical_calls_on_both_sides_leave_the_result_clean()
    {
        var log = new SideEffectLog();
        var runner = Runner(log, (l, _, path) => l.Add("http", "POST /errorlog", "path=" + path, true, false));

        var result = await runner.RunAsync([Get("1", "/"), Get("2", "/report")], Legacy, Migrated, Token);

        result.SideEffects.Count.ShouldBe(4);
        result.Diffs.ShouldBeEmpty();
        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task An_unanswered_call_makes_the_result_not_clean_even_when_both_sides_made_it()
    {
        var log = new SideEffectLog();
        var runner = Runner(log, (l, _, _) => l.Add("http", "POST /unknown", null, true, unmatched: true));

        var result = await runner.RunAsync([Get("1", "/")], Legacy, Migrated, Token);

        result.Diffs.ShouldBeEmpty();
        result.SideEffectsUnmatched.ShouldBe(2);
        result.Clean.ShouldBeFalse();
    }

    [Fact]
    public async Task A_call_after_the_last_response_counts_in_its_pass_outside_every_exchange()
    {
        var log = new SideEffectLog();
        var runner = Runner(log, (l, app, path) =>
        {
            if (app == "legacy" && path == "/")
            {
                // Fire and forget, as an error mailer on a background thread would.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(50);
                    l.Add("smtp", "mail to ops@example.test: Error", null, true, false);
                });
            }
        }, settleMs: 500);

        var result = await runner.RunAsync([Get("1", "/")], Legacy, Migrated, Token);

        var call = result.SideEffects.ShouldHaveSingleItem();
        call.Target.ShouldBe("legacy");
        call.ExchangeId.ShouldBeNull();
        var diff = result.Diffs.ShouldHaveSingleItem();
        diff.ExchangeId.ShouldBe(ReplayResult.SideEffectsExchangeId);
        diff.Migrated.ShouldBeNull();
    }

    [Fact]
    public async Task Without_a_log_nothing_about_side_effects_is_claimed()
    {
        var runner = new HttpReplayRunner(
            NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => new AppsThatCallOut(new SideEffectLog(), (_, _, _) => { }));

        var result = await runner.RunAsync([Get("1", "/")], Legacy, Migrated, Token);

        result.SideEffectsCompared.ShouldBeFalse();
        result.SideEffects.ShouldBeEmpty();
    }
}
