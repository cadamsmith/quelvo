using System.Net;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>A pass saved as expected results, and a later run of one app against it (ADR 0197).</summary>
public class SavedPassTests
{
    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    private sealed class FakeApps(Func<string, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public HttpResponseMessage Respond(string path, string host = "migrated.test") => respond(host, path);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request.RequestUri.Host, request.RequestUri.PathAndQuery));
        }
    }

    private sealed class NoReset : IStateResetter
    {
        public Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Each target's database holds one order; its total is whatever the test says for that target.</summary>
    private sealed class OrderCapture(Func<string, string> total) : IDatabaseStateCapture
    {
        public Task<DatabaseState> CaptureAsync(ReplayTarget target, CancellationToken cancellationToken = default)
        {
            var orders = new TableContents("dbo.Orders", ["Id", "Total"], ["Id"], [["1", total(target.Name)]], []);
            return Task.FromResult(new DatabaseState([new DatabaseContents("app", [orders])]));
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static RecordedExchange Get(string id, string path) =>
        new() { Id = id, Request = { Method = "GET", PathAndQuery = path } };

    private static HttpReplayRunner Runner(FakeApps apps, ReplayPass? saved = null, IReadOnlyList<RecordedExchange>? recording = null) =>
        new(NormalizingDiffEngine.CreateDefault(Legacy.BaseAddress, Migrated.BaseAddress, recording, saved), new NoReset(), () => apps);

    private static ReplayPass SavedPass(DateTimeOffset startedAt, params (string Id, string Path, string Body)[] responses) =>
        new(Legacy, startedAt, startedAt.AddMinutes(1), [.. responses.Select(r => new PassExchange(
            r.Id, "GET", r.Path,
            new ResponseSnapshot(200, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "text/html; charset=utf-8" }, r.Body),
            []))]);

    [Fact]
    public async Task A_saved_pass_gives_the_same_result_as_the_live_legacy_app()
    {
        // The legacy app links to its own origin and stores a total; the migrated app differs on one page and the total.
        var apps = new FakeApps((host, path) => Text(path == "/b" && host == "migrated.test"
            ? "changed"
            : $"<a href=\"http://{host}/home\">page {path}</a>"));
        var capture = new OrderCapture(name => name == "legacy" ? "10.00" : "12.00");
        IReadOnlyList<RecordedExchange> recording = [Get("a", "/"), Get("b", "/b")];
        var ct = TestContext.Current.CancellationToken;

        var live = await new HttpReplayRunner(
            NormalizingDiffEngine.CreateDefault(Legacy.BaseAddress, Migrated.BaseAddress, recording), new NoReset(), () => apps)
        { DatabaseCapture = capture }.RunAsync(recording, Legacy, Migrated, ct);

        var pass = await new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoReset(), () => apps)
        { DatabaseCapture = capture }.RunPassAsync(recording, Legacy, cancellationToken: ct);
        var saved = ReplayPassFile.FromJson(ReplayPassFile.ToJson(pass));
        var replayed = await new HttpReplayRunner(
            NormalizingDiffEngine.CreateDefault(migratedOrigin: Migrated.BaseAddress, recording: recording, savedLegacy: saved), new NoReset(), () => apps)
        { DatabaseCapture = capture }.RunAgainstAsync(recording, saved, Migrated, ct);

        replayed.Diffs.ShouldBe(live.Diffs);
        replayed.DatabaseCompared.ShouldBeTrue();
        replayed.Diffs.ShouldContain(d => d.ExchangeId == ReplayResult.DatabaseExchangeId && d.Classification == DiffClassification.Meaningful);
        replayed.Exchanges.Select(e => e.Legacy.Body).ShouldBe(live.Exchanges.Select(e => e.Legacy.Body));
        replayed.Exchanges[0].Legacy.Headers["content-type"].ShouldStartWith("text/html");
    }

    [Fact]
    public async Task Only_the_migrated_app_is_sent_requests_when_comparing_against_a_saved_pass()
    {
        var apps = new FakeApps((_, path) => Text("page " + path));
        var saved = SavedPass(DateTimeOffset.Now, ("a", "/", "page /"));

        var result = await Runner(apps, saved).RunAgainstAsync([Get("a", "/")], saved, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.ShouldBe(["http://migrated.test/"]);
        result.Clean.ShouldBeTrue();
        result.RequestsReplayed.ShouldBe(1);
    }

    [Fact]
    public async Task Timestamps_of_the_saved_pass_are_noise_a_day_later()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var saved = SavedPass(
            yesterday,
            ("a", "/clock", $"at {yesterday.UtcDateTime.AddSeconds(10):yyyy-MM-dd'T'HH:mm:ss}Z"),
            ("b", "/local", $"at {yesterday.DateTime.AddSeconds(10):M/d/yyyy h:mm:ss tt}"));
        var apps = new FakeApps((_, path) => Text(path == "/clock"
            ? $"at {DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss}Z"
            : $"at {DateTime.Now:M/d/yyyy h:mm:ss tt}"));

        // Dated headers too: the response's Date, its cache dates and a persistent cookie's expiry.
        static Dictionary<string, string> Dated(DateTimeOffset at) => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "text/html; charset=utf-8",
            ["Date"] = at.ToString("r"),
            ["Expires"] = at.AddHours(1).ToString("r"),
            ["Last-Modified"] = at.AddDays(-3).ToString("r"),
            ["Cache-Control"] = "public, max-age=3600",
            ["Set-Cookie"] = $"theme=dark; expires={at.AddDays(30):r}; path=/",
        };
        saved = saved with
        {
            Exchanges = [.. saved.Exchanges, new PassExchange("c", "GET", "/cached", new ResponseSnapshot(200, Dated(yesterday), "cached"), [])],
        };
        var dated = new FakeApps((_, path) =>
        {
            if (path != "/cached")
            {
                return apps.Respond(path);
            }

            var response = Text("cached");
            foreach (var (name, value) in Dated(DateTimeOffset.UtcNow).Where(h => h.Key != "Content-Type"))
            {
                if (!response.Headers.TryAddWithoutValidation(name, value))
                {
                    response.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }

            return response;
        });

        var result = await Runner(dated, saved).RunAgainstAsync(
            [Get("a", "/clock"), Get("b", "/local"), Get("c", "/cached")], saved, Migrated, TestContext.Current.CancellationToken);

        result.Diffs.Where(d => d.Classification != DiffClassification.Harmless).ShouldBeEmpty();
        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task A_date_outside_the_saved_pass_stays_a_real_difference()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var stored = yesterday.UtcDateTime.AddHours(-3);
        var saved = SavedPass(yesterday, ("a", "/order", $"placed {stored:yyyy-MM-dd'T'HH:mm:ss}Z"));
        var apps = new FakeApps((_, _) => Text($"placed {DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss}Z"));

        var result = await Runner(apps, saved).RunAgainstAsync([Get("a", "/order")], saved, Migrated, TestContext.Current.CancellationToken);

        result.Diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    [Fact]
    public void Database_timestamps_of_the_saved_pass_are_noise_too()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var saved = SavedPass(yesterday);
        var engine = NormalizingDiffEngine.CreateDefault(savedLegacy: saved);
        static DatabaseState Orders(DateTime placed) => new([new DatabaseContents("app", [new TableContents(
            "dbo.Orders", ["Id", "Placed"], ["Id"], [["1", placed.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)]], [])])]);

        var diffs = engine.CompareDatabases(Orders(yesterday.UtcDateTime.AddSeconds(5)), Orders(DateTime.UtcNow));

        diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public async Task A_recorded_request_the_saved_pass_did_not_answer_is_skipped_not_sent()
    {
        var apps = new FakeApps((_, path) => Text("page " + path));
        var saved = SavedPass(DateTimeOffset.Now, ("a", "/", "page /")) with
        {
            Skipped = [new SkippedExchange("c", "POST", "/upload", "request body not recorded")],
        };

        var result = await Runner(apps, saved).RunAgainstAsync(
            [Get("a", "/"), Get("b", "/new"), Get("c", "/upload")], saved, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.ShouldBe(["http://migrated.test/"]);
        result.Skipped.Select(s => (s.ExchangeId, s.Reason)).ShouldBe(
            [("b", "not in the expected results"), ("c", "request body not recorded")]);
    }

    [Fact]
    public async Task A_saved_pass_from_another_recording_is_refused()
    {
        var saved = SavedPass(DateTimeOffset.Now, ("zz", "/other", "x"));

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => Runner(new FakeApps((_, _) => Text("x")), saved)
            .RunAgainstAsync([Get("a", "/")], saved, Migrated, TestContext.Current.CancellationToken));

        ex.Message.ShouldContain("zz (GET /other)");
    }

    [Fact]
    public async Task Database_state_is_compared_only_when_both_passes_have_it()
    {
        var saved = SavedPass(DateTimeOffset.Now, ("a", "/", "page /")) with
        {
            Database = new DatabaseState([new DatabaseContents("app", [])]),
        };

        var result = await Runner(new FakeApps((_, path) => Text("page " + path)), saved)
            .RunAgainstAsync([Get("a", "/")], saved, Migrated, TestContext.Current.CancellationToken);

        result.DatabaseCompared.ShouldBeFalse();
    }

    [Fact]
    public void A_file_of_another_format_is_refused()
    {
        var json = ReplayPassFile.ToJson(SavedPass(DateTimeOffset.Now)).Replace("\"format\": 1", "\"format\": 99", StringComparison.Ordinal);

        Should.Throw<InvalidDataException>(() => ReplayPassFile.FromJson(json)).Message.ShouldContain("format 99");
    }

    [Fact]
    public void The_saved_pass_keeps_its_clock_offset()
    {
        var startedAt = new DateTimeOffset(2026, 12, 11, 9, 30, 0, TimeSpan.FromHours(-5));

        var saved = ReplayPassFile.FromJson(ReplayPassFile.ToJson(SavedPass(startedAt)));

        saved.StartedAt.ShouldBe(startedAt);
        saved.StartedAt.Offset.ShouldBe(TimeSpan.FromHours(-5));
    }
}
