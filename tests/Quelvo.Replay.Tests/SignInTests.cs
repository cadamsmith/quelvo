using System.Net;
using System.Text;
using Quelvo.Recorder.Web;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

public class SignInTests
{
    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    // Test values for invented accounts; a real run reads them from the environment.
    private const string HashKey = "test-hash-key-0123456789";
    private const string Password = "test-password";
    private const string Token = "__RequestVerificationToken";
    private const string Redacted = "%5BREDACTED%5D";

    private static readonly string FrontDeskKey = SignInProfile.UserKey(HashKey, "frontdesk");

    private static readonly Dictionary<string, string> Variables = new(StringComparer.Ordinal)
    {
        ["TEST_HASH_KEY"] = HashKey,
        ["TEST_PASSWORD"] = Password,
    };

    private const string ProfileJson = """
        {
          // Comments and trailing commas are allowed, as in the accept file.
          "loginPath": "/Account/Login",
          "userNameField": "UserName",
          "passwordField": "Password",
          "extraFields": { "RememberMe": "false" },
          "hashKeyVariable": "TEST_HASH_KEY",
          "users": [ { "userName": "frontdesk", "passwordVariable": "TEST_PASSWORD" }, ],
        }
        """;

    private static SignInProfile Profile() => SignInProfile.Parse(ProfileJson, name => Variables.GetValueOrDefault(name));

    /// <summary>
    /// A fake app with forms sign-in. The login page sets an antiforgery cookie and carries a token; a POST with the
    /// right password redirects and sets the auth cookie; other pages answer 200 only with that cookie.
    /// </summary>
    private sealed class FakeApps : HttpMessageHandler
    {
        public List<(string Host, HttpMethod Method, string Path, string? Cookie, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var host = request.RequestUri!.Host;
            var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : null;
            var path = request.RequestUri.AbsolutePath;
            Requests.Add((host, request.Method, path, cookie, body));

            if (path == "/Account/Login" && request.Method == HttpMethod.Get)
            {
                var page = Html($"""<form method="post"><input type="hidden" name="{Token}" value="tok-{host}" /><input name="UserName" /><input type="hidden" name="ReturnUrl" value="" /></form>""");
                page.Headers.TryAddWithoutValidation("Set-Cookie", $"af={host}; path=/");
                return page;
            }

            if (path == "/Account/Login")
            {
                if (body is null || !body.Contains($"Password={Password}", StringComparison.Ordinal)
                    || !body.Contains($"{Token}=tok-{host}", StringComparison.Ordinal))
                {
                    return Html("Sign in: the user name or password is wrong.");
                }

                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/", UriKind.Relative);
                redirect.Headers.TryAddWithoutValidation("Set-Cookie", "auth=frontdesk; path=/; HttpOnly");
                return redirect;
            }

            return cookie is not null && cookie.Contains("auth=frontdesk", StringComparison.Ordinal)
                ? Html("Front Desk (Staff)")
                : new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("/Account/Login", UriKind.Relative) } };
        }

        private static HttpResponseMessage Html(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };
    }

    private static (HttpReplayRunner Runner, FakeApps Apps) Create(SignInProfile? profile)
    {
        var apps = new FakeApps();
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => apps) { SignIn = profile };
        return (runner, apps);
    }

    private static RecordedExchange Get(string id, string path, string session = "a", string? userKey = null, bool cookie = true)
    {
        var exchange = new RecordedExchange { Id = id, SessionKey = session, UserKey = userKey, Request = { Method = "GET", PathAndQuery = path } };
        if (cookie)
        {
            exchange.Request.Headers["Cookie"] = HttpReplayRunner.RedactedValue;
            exchange.Request.Redacted.Add("header:Cookie");
        }

        return exchange;
    }

    private static RecordedExchange LoginPost(string id, string userName = Redacted)
    {
        var form = $"{Token}={Redacted}&UserName={userName}&Password={Redacted}&RememberMe=false";
        var exchange = Get(id, "/Account/Login?ReturnUrl=%2Fcalendar");
        exchange.Request.Method = "POST";
        exchange.Request.Body = form;
        exchange.Request.BodyBytes = form.Length;
        exchange.Request.Headers["Content-Type"] = "application/x-www-form-urlencoded";
        exchange.Request.Redacted.AddRange(["form:" + Token, "form:Password"]);
        if (userName == Redacted)
        {
            exchange.Request.Redacted.Add("form:UserName");
        }

        return exchange;
    }

    [Fact]
    public void User_keys_are_computed_as_the_recorder_computes_them()
    {
        var recorder = new ScrubPolicy(hashKey: Encoding.UTF8.GetBytes(HashKey));

        SignInProfile.UserKey(HashKey, "frontdesk").ShouldBe(recorder.Hash("frontdesk"));
        SignInProfile.UserKey(HashKey, "Zoë").ShouldBe(recorder.Hash("Zoë"));
        Profile().ByKey(recorder.Hash("frontdesk"))!.UserName.ShouldBe("frontdesk");
    }

    [Theory]
    [InlineData("""{ "loginPath": "/Account/Login", "userNameField": "U", "passwordField": "P", "hashKeyVariable": "TEST_HASH_KEY", "users": [ { "userName": "a", "passwordVariable": "NOT_SET" } ] }""", "NOT_SET, which is not set")]
    [InlineData("""{ "loginPath": "/Account/Login", "userNameField": "U", "passwordField": "P", "hashKeyVariable": "SHORT_KEY", "users": [ { "userName": "a", "passwordVariable": "TEST_PASSWORD" } ] }""", "shorter than 16")]
    [InlineData("""{ "loginPath": "/Account/Login", "userNameField": "U", "passwordField": "P", "hashKeyVariable": "TEST_HASH_KEY", "users": [] }""", "lists no users")]
    [InlineData("""{ "loginPath": "/Account/Login", "userNameField": "U", "passwordField": "P", "hashKeyVariable": "TEST_HASH_KEY", "password": "x", "users": [ { "userName": "a", "passwordVariable": "TEST_PASSWORD" } ] }""", "not a valid sign-in file")]
    [InlineData("""{ "loginPath": "Account/Login", "userNameField": "U", "passwordField": "P", "hashKeyVariable": "TEST_HASH_KEY", "users": [ { "userName": "a", "passwordVariable": "TEST_PASSWORD" } ] }""", "must start with '/'")]
    [InlineData("""{ "userNameField": "U", "passwordField": "P", "hashKeyVariable": "TEST_HASH_KEY", "users": [ { "userName": "a", "passwordVariable": "TEST_PASSWORD" } ] }""", "has no loginPath")]
    public void A_bad_sign_in_file_is_refused(string json, string message)
    {
        var environment = new Dictionary<string, string>(Variables) { ["SHORT_KEY"] = "short" };

        var ex = Should.Throw<InvalidDataException>(() => SignInProfile.Parse(json, name => environment.GetValueOrDefault(name)));

        ex.Message.ShouldContain(message);
    }

    [Fact]
    public void A_user_never_shows_its_password()
    {
        Profile().Users.Single().ToString().ShouldNotContain(Password);
    }

    [Fact]
    public void Only_a_form_post_to_the_login_path_is_a_login()
    {
        var profile = Profile();

        profile.IsLoginPost(LoginPost("1").Request).ShouldBeTrue();
        profile.IsLoginPost(Get("2", "/Account/Login").Request).ShouldBeFalse();
        var other = LoginPost("3");
        other.Request.PathAndQuery = "/Account/LoginHelp";
        profile.IsLoginPost(other.Request).ShouldBeFalse();
    }

    [Fact]
    public async Task A_recorded_login_gets_the_test_account_of_the_user_it_signed_in()
    {
        var (runner, apps) = Create(Profile());

        var result = await runner.RunAsync(
            [
                Get("1", "/Account/Login", cookie: false),
                LoginPost("2"),
                Get("3", "/calendar", userKey: FrontDeskKey),
            ],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Count.ShouldBe(6, "no scripted sign-in: the recording has its own login");
        apps.Requests.Where(r => r.Method == HttpMethod.Post).Select(r => r.Body).ShouldBe(
        [
            $"{Token}=tok-legacy.test&UserName=frontdesk&Password={Password}&RememberMe=false",
            $"{Token}=tok-migrated.test&UserName=frontdesk&Password={Password}&RememberMe=false",
        ]);
        result.Exchanges[2].Legacy.Body.ShouldBe("Front Desk (Staff)");
        result.Exchanges[1].Refreshed.ShouldBe(["form:" + Token, "form:UserName", "form:Password"], ignoreOrder: true);
        result.Exchanges[1].Redacted.ShouldBe(["header:Cookie"]);
        result.SignIns.ShouldBe(
        [
            new SignInAttempt("legacy", "frontdesk", "2", Recorded: true, 302, Succeeded: true),
            new SignInAttempt("migrated", "frontdesk", "2", Recorded: true, 302, Succeeded: true),
        ]);
        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task A_kept_user_name_picks_the_account_without_looking_ahead()
    {
        var (runner, apps) = Create(Profile());

        var result = await runner.RunAsync(
            [Get("1", "/Account/Login", cookie: false), LoginPost("2", userName: "FrontDesk")],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.First(r => r.Method == HttpMethod.Post).Body.ShouldBe(
            $"{Token}=tok-legacy.test&UserName=FrontDesk&Password={Password}&RememberMe=false");
        result.SignIns.Count.ShouldBe(2);
        result.SignIns.ShouldAllBe(s => s.Succeeded && s.Recorded);
    }

    [Fact]
    public async Task A_session_recorded_as_signed_in_is_signed_in_first_on_each_target()
    {
        var (runner, apps) = Create(Profile());

        var result = await runner.RunAsync(
            [Get("1", "/calendar", userKey: FrontDeskKey), Get("2", "/rooms", userKey: FrontDeskKey)],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        apps.Requests.Select(r => (r.Host, r.Method.Method, r.Path)).ShouldBe(
        [
            ("legacy.test", "GET", "/Account/Login"), ("legacy.test", "POST", "/Account/Login"),
            ("legacy.test", "GET", "/calendar"), ("legacy.test", "GET", "/rooms"),
            ("migrated.test", "GET", "/Account/Login"), ("migrated.test", "POST", "/Account/Login"),
            ("migrated.test", "GET", "/calendar"), ("migrated.test", "GET", "/rooms"),
        ]);
        var post = apps.Requests[1];
        post.Cookie.ShouldBe("af=legacy.test");
        post.Body.ShouldBe($"{Token}=tok-legacy.test&ReturnUrl=&RememberMe=false&UserName=frontdesk&Password={Password}");
        apps.Requests[2].Cookie.ShouldNotBeNull();
        apps.Requests[2].Cookie!.ShouldContain("auth=frontdesk");
        apps.Requests[2].Cookie!.ShouldContain("af=legacy.test");
        result.Exchanges.ShouldAllBe(e => e.Legacy.Body == "Front Desk (Staff)" && e.Migrated.Body == "Front Desk (Staff)");
        result.SignIns.ShouldBe(
        [
            new SignInAttempt("legacy", "frontdesk", "1", Recorded: false, 302, Succeeded: true),
            new SignInAttempt("migrated", "frontdesk", "1", Recorded: false, 302, Succeeded: true),
        ]);
        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task A_static_file_recorded_without_a_user_does_not_sign_the_session_out()
    {
        var (runner, apps) = Create(Profile());

        var result = await runner.RunAsync(
            [
                Get("1", "/calendar", userKey: FrontDeskKey),
                Get("2", "/Content/site.css"),
                Get("3", "/rooms", userKey: FrontDeskKey),
            ],
            Legacy, Migrated, TestContext.Current.CancellationToken);

        result.SignIns.Count.ShouldBe(2);
        apps.Requests.Count(r => r.Method == HttpMethod.Post).ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_sign_in_makes_the_result_not_clean()
    {
        var environment = new Dictionary<string, string>(Variables) { ["TEST_PASSWORD"] = "wrong-password" };
        var (runner, _) = Create(SignInProfile.Parse(ProfileJson, name => environment.GetValueOrDefault(name)));

        var result = await runner.RunAsync(
            [Get("1", "/calendar", userKey: FrontDeskKey)], Legacy, Migrated, TestContext.Current.CancellationToken);

        result.Diffs.Where(d => d.Classification == DiffClassification.Meaningful).ShouldBeEmpty(
            "both sides are equally signed out, which is exactly what must not pass as clean");
        result.SignInsFailed.ShouldBe(2);
        result.SignIns[0].Error.ShouldBe("answered 200, not a redirect");
        result.Clean.ShouldBeFalse();
    }

    [Fact]
    public async Task Users_without_an_account_and_runs_without_a_profile_sign_nobody_in()
    {
        var other = SignInProfile.UserKey(HashKey, "someone-else");
        foreach (var profile in new[] { Profile(), null })
        {
            var (runner, apps) = Create(profile);

            var result = await runner.RunAsync(
                [Get("1", "/calendar", userKey: other), LoginPost("2"), Get("3", "/rooms", userKey: other)],
                Legacy, Migrated, TestContext.Current.CancellationToken);

            result.SignIns.ShouldBeEmpty();
            apps.Requests.Count.ShouldBe(6);
            apps.Requests[1].Body!.ShouldContain($"Password={Redacted}");
        }
    }
}
