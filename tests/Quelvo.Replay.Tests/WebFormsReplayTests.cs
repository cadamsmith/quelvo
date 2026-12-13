using System.Net;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>Web Forms postbacks in replay (ADR 0193).</summary>
public class WebFormsReplayTests
{
    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));
    private const string Redacted = "%5BREDACTED%5D";
    private const string Token = "__RequestVerificationToken";

    private sealed class FakeApps(Func<string, HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Host, HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.Host, request, body));
            return respond(request.RequestUri!.Host, request);
        }

        public List<string?> Posts(string host) =>
            Requests.Where(r => r.Host == host && r.Request.Method == HttpMethod.Post).Select(r => r.Body).ToList();
    }

    private static (HttpReplayRunner Runner, FakeApps Apps) Create(Func<string, HttpRequestMessage, HttpResponseMessage> respond)
    {
        var apps = new FakeApps(respond);
        return (new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => apps), apps);
    }

    private static HttpResponseMessage Html(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static RecordedExchange Get(string id, string path) =>
        new() { Id = id, Request = { Method = "GET", PathAndQuery = path } };

    /// <summary>A recorded postback; every field whose value is the placeholder is listed as redacted.</summary>
    private static RecordedExchange Postback(string id, string path, string form, bool withCookie = true)
    {
        var exchange = new RecordedExchange { Id = id, Request = { Method = "POST", PathAndQuery = path, Body = form } };
        exchange.Request.BodyBytes = form.Length;
        exchange.Request.Headers["Content-Type"] = "application/x-www-form-urlencoded";
        if (withCookie)
        {
            exchange.Request.Headers["Cookie"] = HttpReplayRunner.RedactedValue;
            exchange.Request.Redacted.Add("header:Cookie");
        }

        foreach (var pair in form.Split('&').Where(p => p.EndsWith("=" + Redacted, StringComparison.Ordinal)))
        {
            exchange.Request.Redacted.Add("form:" + Uri.UnescapeDataString(pair[..pair.IndexOf('=')]));
        }

        return exchange;
    }

    private static string WebFormsPage(string viewState, string eventValidation, string extra = "") =>
        "<form method=\"post\" action=\"./Edit\" id=\"ctl01\"><div class=\"aspNetHidden\">" +
        $"<input type=\"hidden\" name=\"__VIEWSTATE\" id=\"__VIEWSTATE\" value=\"{viewState}\" />{extra}</div>" +
        "<div class=\"aspNetHidden\"><input type=\"hidden\" name=\"__VIEWSTATEGENERATOR\" id=\"__VIEWSTATEGENERATOR\" value=\"5C3D2A1B\" />" +
        $"<input type=\"hidden\" name=\"__EVENTVALIDATION\" id=\"__EVENTVALIDATION\" value=\"{eventValidation}\" /></div>" +
        "<input name=\"ctl00$MainContent$Name\" type=\"text\" id=\"MainContent_Name\" /></form>";

    private static string RazorPage(string token) =>
        $"<form method=\"post\"><input name=\"Name\" type=\"text\" id=\"Name\" /><input name=\"{Token}\" type=\"hidden\" value=\"{token}\" /></form>";

    private const string RecordedEdit =
        $"__EVENTTARGET=&__EVENTARGUMENT=&__VIEWSTATE={Redacted}&__VIEWSTATEGENERATOR=5C3D2A1B&__EVENTVALIDATION={Redacted}" +
        "&ctl00%24MainContent%24Name=Mug&ctl00%24MainContent%24SaveButton=%5B+Save+%5D";

    [Fact]
    public async Task Each_web_forms_target_gets_the_state_fields_of_its_own_page()
    {
        var (runner, apps) = Create((host, request) => request.Method == HttpMethod.Get
            ? Html(WebFormsPage($"vs-{host}+/=", $"ev-{host}"))
            : Html("saved"));

        var result = await runner.RunAsync(
            [Get("1", "/Catalog/Edit/1"), Postback("2", "/Catalog/Edit/1", RecordedEdit)], Legacy, Migrated,
            TestContext.Current.CancellationToken);

        apps.Posts("legacy.test").ShouldBe([
            "__EVENTTARGET=&__EVENTARGUMENT=&__VIEWSTATE=vs-legacy.test%2B%2F%3D&__EVENTVALIDATION=ev-legacy.test" +
            "&__VIEWSTATEGENERATOR=5C3D2A1B&ctl00%24MainContent%24Name=Mug&ctl00%24MainContent%24SaveButton=%5B+Save+%5D"]);
        apps.Posts("migrated.test").Single()!.ShouldContain("__VIEWSTATE=vs-migrated.test");
        result.Exchanges[1].Refreshed.ShouldBe(["form:__VIEWSTATE", "form:__EVENTVALIDATION"]);
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie"]);
    }

    [Fact]
    public async Task Split_view_state_is_replaced_as_one_set_even_when_the_page_splits_it_differently()
    {
        const string parts =
            "<input type=\"hidden\" name=\"__VIEWSTATEFIELDCOUNT\" value=\"3\" />" +
            "<input type=\"hidden\" name=\"__VIEWSTATE1\" value=\"b\" /><input type=\"hidden\" name=\"__VIEWSTATE2\" value=\"c\" />";
        var (runner, apps) = Create((_, request) => request.Method == HttpMethod.Get ? Html(WebFormsPage("a", "ev", parts)) : Html("ok"));
        var recorded = $"__VIEWSTATEFIELDCOUNT={Redacted}&__VIEWSTATE={Redacted}&__VIEWSTATE1={Redacted}&__EVENTVALIDATION={Redacted}&Qty=2";

        var result = await runner.RunAsync(
            [Get("1", "/Order"), Postback("2", "/Order", recorded)], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Posts("legacy.test").ShouldBe([
            "__VIEWSTATE=a&__VIEWSTATEFIELDCOUNT=3&__VIEWSTATE1=b&__VIEWSTATE2=c&__EVENTVALIDATION=ev&Qty=2"]);
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie"]);
    }

    [Fact]
    public async Task A_target_whose_form_has_no_view_state_gets_the_postback_translated()
    {
        var (runner, apps) = Create((host, request) =>
        {
            if (request.Method != HttpMethod.Get)
            {
                return Html("saved");
            }

            if (host == "legacy.test")
            {
                return Html(WebFormsPage("vs", "ev"));
            }

            var page = Html(RazorPage("tok+1"));
            page.Headers.TryAddWithoutValidation("Set-Cookie", "af=cookie-value; path=/");
            return page;
        });

        // Recorded without a Cookie header: the rewrite still needs its antiforgery cookie.
        var result = await runner.RunAsync(
            [Get("1", "/Catalog/Edit/1"), Postback("2", "/Catalog/Edit/1", RecordedEdit, withCookie: false)], Legacy, Migrated,
            TestContext.Current.CancellationToken);

        var post = apps.Requests.Last();
        post.Host.ShouldBe("migrated.test");
        post.Body.ShouldBe($"Name=Mug&SaveButton=%5B+Save+%5D&{Token}=tok%2B1");
        post.Request.Headers.GetValues("Cookie").ShouldBe(["af=cookie-value"]);
        apps.Requests.Single(r => r.Host == "legacy.test" && r.Request.Method == HttpMethod.Post).Request.Headers
            .Contains("Cookie").ShouldBeFalse();
        result.Exchanges[1].Refreshed.ShouldBe(["form:__VIEWSTATE", "form:__EVENTVALIDATION"]);
        result.Exchanges[1].Redacted.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_script_that_mentions_a_form_does_not_replace_the_form_page()
    {
        var (runner, apps) = Create((_, request) => request.RequestUri!.AbsolutePath switch
        {
            "/Catalog/Edit/1" when request.Method == HttpMethod.Get => Html(WebFormsPage("vs", "ev")),
            "/bundles/app" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("var t = '<form method=\"post\"></form>';", Encoding.UTF8, "text/javascript"),
            },
            _ => Html("saved"),
        });

        await runner.RunAsync(
            [Get("1", "/Catalog/Edit/1"), Get("2", "/bundles/app"), Postback("3", "/Catalog/Edit/1", RecordedEdit)],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Posts("legacy.test").Single()!.ShouldContain("__VIEWSTATE=vs&");
    }

    [Fact]
    public async Task Without_a_form_page_in_the_session_the_postback_is_sent_as_recorded()
    {
        var (runner, apps) = Create((_, _) => Html("<p>no form</p>"));

        var result = await runner.RunAsync(
            [Get("1", "/"), Postback("2", "/Catalog/Edit/1", RecordedEdit)], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Posts("migrated.test").ShouldBe([RecordedEdit]);
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie", "form:__VIEWSTATE", "form:__EVENTVALIDATION"]);
    }

    [Fact]
    public async Task A_form_post_that_is_not_a_postback_is_left_alone_on_a_web_forms_target()
    {
        var (runner, apps) = Create((_, request) => request.Method == HttpMethod.Get ? Html(WebFormsPage("vs", "ev")) : Html("ok"));
        const string search = "ctl00%24q=mugs&page=2";

        await runner.RunAsync(
            [Get("1", "/"), Postback("2", "/Search", search)], Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Posts("legacy.test").ShouldBe([search]);
    }

    [Fact]
    public void The_state_inputs_and_their_emptied_div_are_removed()
    {
        var page = WebFormsPage("abc", "def");

        new WebFormsStateNormalizer().Normalize(page).ShouldBe(
            "<form method=\"post\" action=\"./Edit\" id=\"ctl01\">" +
            "<input name=\"ctl00$MainContent$Name\" type=\"text\" id=\"MainContent_Name\" /></form>");
    }

    [Theory]
    [InlineData("<input type=\"text\" name=\"__EVENTTARGET\" value=\"x\" />")] // not hidden
    [InlineData("<input type=\"hidden\" name=\"__VIEWSTATEX\" value=\"x\" />")] // another name
    [InlineData("<input type=\"hidden\" name=\"Id\" value=\"13\" />")]
    [InlineData("<div class=\"aspNetHidden\"><input type=\"hidden\" name=\"Id\" value=\"13\" /></div>")] // a div with more in it
    public void Other_inputs_are_kept(string html) => new WebFormsStateNormalizer().Normalize(html).ShouldBe(html);

    [Fact]
    public void Pages_that_differ_only_in_web_forms_state_differ_harmlessly()
    {
        var engine = NormalizingDiffEngine.CreateDefault();
        ResponseSnapshot Page(string body) =>
            new(200, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "text/html" }, body, null);

        var diffs = engine.Compare("1", Page(WebFormsPage("one", "two")), Page(WebFormsPage("three", "four")));

        diffs.ShouldNotBeEmpty();
        diffs.ShouldAllBe(d => d.Classification == DiffClassification.Harmless);
    }
}
