namespace Quelvo.Codemods.Tests;

public class FormsSignInCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "FormsSignIn");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";

    private readonly FormsSignInCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        changes.Files.Keys.ShouldBe(["SignOnMiddleware.cs"]);
        changes.Files["SignOnMiddleware.cs"].ShouldBe(Folder("after")["SignOnMiddleware.cs"]);
        changes.Notes.ShouldHaveSingleItem().ShouldContain("AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new Dictionary<string, string>(before) { ["SignOnMiddleware.cs"] = _codemod.Apply(new ProjectSnapshot(ProjectFile, before)).Files["SignOnMiddleware.cs"]! };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // No ASP.NET Core context in reach.
    [InlineData("public class C { void P(string n) { FormsAuthentication.SetAuthCookie(n, false); } }\n", "no ASP.NET Core HttpContext")]
    // The cookiePath overload.
    [InlineData("public class C { void P(HttpContext c, string n) { FormsAuthentication.SetAuthCookie(n, false, \"/\"); } }\n", "overload")]
    // A caller that is not async, and a public method whose callers cannot all be seen.
    [InlineData("public class C { void Q(HttpContext c) { P(c, \"n\"); } void P(HttpContext c, string n) { FormsAuthentication.SetAuthCookie(n, false); } }\n", "call statement in an async method")]
    [InlineData("public class C { public void P(HttpContext c, string n) { FormsAuthentication.SetAuthCookie(n, false); } }\n", "not private")]
    // Inside a lambda.
    [InlineData("public class C { async Task P(HttpContext c) { Action a = () => FormsAuthentication.SetAuthCookie(\"n\", false); } }\n", "not a statement")]
    public void Leaves_sign_ins_it_cannot_await_with_a_note(string code, string reason)
    {
        var changes = _codemod.Apply(Project(code));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Fact]
    public void Uses_the_static_accessor_where_the_project_has_one()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = Library,
            ["CurrentHttpContext.cs"] = "public static class CurrentHttpContext { }\n",
            ["Code.cs"] = "public class C { async Task P(string n) { FormsAuthentication.SetAuthCookie(n, true); } }\n",
        };

        _codemod.Apply(new ProjectSnapshot("App.csproj", files)).Files["Code.cs"]!
            .ShouldContain("await CurrentHttpContext.Value.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,");
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    public void Leaves_SetAuthCookie_outside_libraries_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project("public class C { async Task P(HttpContext c) { FormsAuthentication.SetAuthCookie(\"n\", false); } }\n", projectText))
            .ShouldBeSameAs(ProjectChanges.None);
    }

    private const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";

    private static string Account(string signIn) => $$"""
        using System.Web;
        using System.Web.Security;

        public class AccountController : Controller
        {
            [HttpPost]
            public ActionResult Login(LoginForm form)
            {
                var user = Users.Find(form.UserName);
        {{signIn}}
                return RedirectToAction("Index", "Home");
            }

            [HttpPost]
            public ActionResult Logout()
            {
                FormsAuthentication.SignOut();
                Session.Abandon();
                return RedirectToAction("Login");
            }
        }

        """;

    private const string Ticket = """
                var ticket = new FormsAuthenticationTicket(1, user.UserName, DateTime.Now, DateTime.Now.AddMinutes(FormsAuthentication.Timeout.TotalMinutes), form.RememberMe, user.Role, FormsAuthentication.FormsCookiePath);
                var cookie = new HttpCookie(FormsAuthentication.FormsCookieName, FormsAuthentication.Encrypt(ticket))
                {
                    HttpOnly = true,
                    Path = FormsAuthentication.FormsCookiePath
                };
        """;

    [Theory]
    // ADR 0124: the cookie outlived the browser session only when it was given the ticket's expiry.
    [InlineData("        if (form.RememberMe)\n        {\n            cookie.Expires = ticket.Expiration;\n        }\n\n", "form.RememberMe")]
    [InlineData("        cookie.Expires = ticket.Expiration;\n", "true")]
    [InlineData("", "false")]
    public void Signs_a_controller_in_and_out_on_the_cookie_scheme(string expiry, string persistent)
    {
        var code = Account(Ticket + expiry + "        Response.Cookies.Add(cookie);\n");

        var changes = _codemod.Apply(Project(code, Web));

        var rewritten = changes.Files["Code.cs"].ShouldNotBeNull();
        rewritten.ShouldContain("    public async Task<ActionResult> Login(LoginForm form)\n");
        rewritten.ShouldContain("        var user = Users.Find(form.UserName);\n        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, "
                                + "new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, user.UserName), new Claim(ClaimTypes.UserData, user.Role ?? string.Empty) }, "
                                + $"CookieAuthenticationDefaults.AuthenticationScheme)), new AuthenticationProperties {{ IsPersistent = {persistent} }});\n\n        return RedirectToAction");
        rewritten.ShouldContain("    public async Task<ActionResult> Logout()\n    {\n        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);\n");
        rewritten.ShouldContain("using Microsoft.AspNetCore.Authentication.Cookies;");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("ClaimTypes.UserData claim");
        _codemod.Apply(Project(rewritten, Web)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("DateTime.Now.AddMinutes(FormsAuthentication.Timeout.TotalMinutes)", "DateTime.Now.AddDays(30)", "not issued now, for the forms timeout")]
    [InlineData("        Response.Cookies.Add(cookie);\n", "        Response.Cookies.Add(cookie);\n        Log(cookie.Value);\n", "used after it is added")]
    [InlineData("        Response.Cookies.Add(cookie);\n", "        Response.SetCookie(cookie);\n", "not added to the response next")]
    public void Leaves_a_ticket_sign_in_it_does_not_recognize_with_a_note(string find, string replace, string reason)
    {
        var code = Account(Ticket + "        Response.Cookies.Add(cookie);\n").Replace(find, replace, StringComparison.Ordinal);

        var changes = _codemod.Apply(Project(code, Web));

        changes.Files["Code.cs"].ShouldNotBeNull().ShouldContain("var ticket = new FormsAuthenticationTicket(");
        changes.Notes.ShouldContain(n => n.Contains("the forms ticket sign-in is left: ", StringComparison.Ordinal) && n.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_an_action_something_else_calls()
    {
        var code = Account(Ticket + "        Response.Cookies.Add(cookie);\n").Replace("FormsAuthentication.SignOut();", "FormsAuthentication.SignOut(); Login(null);", StringComparison.Ordinal);

        var changes = _codemod.Apply(Project(code, Web));

        changes.Notes.ShouldContain(n => n.Contains("not in a controller action that can become async", StringComparison.Ordinal));
        changes.Files["Code.cs"].ShouldNotBeNull().ShouldContain("public ActionResult Login(LoginForm form)");
    }

    [Theory]
    [InlineData("var identity = User.Identity as FormsIdentity; return identity != null ? identity.Ticket.UserData : \"\";",
                "var identity = User.Identity as ClaimsIdentity; return identity != null ? identity.FindFirst(ClaimTypes.UserData)?.Value : \"\";")]
    [InlineData("FormsIdentity identity = (FormsIdentity)User.Identity; return identity.Ticket.UserData;",
                "ClaimsIdentity identity = (ClaimsIdentity)User.Identity; return identity.FindFirst(ClaimTypes.UserData)?.Value;")]
    public void Reads_the_ticket_s_user_data_from_its_claim(string body, string expected)
    {
        var changes = _codemod.Apply(Project("public static class Who { public static string Role(IPrincipal User) { " + body + " } }\n", Web));

        changes.Files["Code.cs"].ShouldBe("using System.Security.Claims;\n\npublic static class Who { public static string Role(IPrincipal User) { " + expected + " } }\n");
    }

    [Fact]
    public void Leaves_a_FormsIdentity_used_for_more_than_its_user_data()
    {
        _codemod.Apply(Project("public static class Who { public static object Role(IPrincipal u) { var i = u.Identity as FormsIdentity; return i.Ticket.Expiration; } }\n", Web))
            .ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_suppress_that_is_not_set_to_true()
    {
        _codemod.Apply(Project("public class C { void P(HttpContext c, bool s) { c.Response.SuppressFormsAuthenticationRedirect = s; } }\n"))
            .ShouldBeSameAs(ProjectChanges.None);
    }
}
