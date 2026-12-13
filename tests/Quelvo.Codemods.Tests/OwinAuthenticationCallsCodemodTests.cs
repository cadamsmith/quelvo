namespace Quelvo.Codemods.Tests;

public class OwinAuthenticationCallsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "OwinAuthenticationCalls");
    private const string ProjectFile = "Tidewater.Desk.csproj";
    private const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";

    private readonly OwinAuthenticationCallsCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = Web };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot("App.csproj", all);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Controllers/AccountController.cs: line 21: OWIN Authentication.SignOut is left: TrySignOut returns a value, so it cannot simply "
            + "become async. ASP.NET Core's is async; await it (ADR 0228).");
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));
        var twice = _codemod.Apply(new ProjectSnapshot(ProjectFile, once));

        twice.Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_an_override_of_a_member_from_outside_the_project()
    {
        const string code = "public class Gate : PackageSignOn\n{\n    public override void SignOut()\n    {\n"
                            + "        CurrentHttpContext.Value.GetOwinContext().Authentication.SignOut();\n    }\n}\n";

        var changes = _codemod.Apply(Project(("Gate.cs", code)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("SignOut overrides a member from outside the project");
    }

    [Fact]
    public void Leaves_a_method_used_as_a_method_group()
    {
        const string code = "public class Gate\n{\n    public void Leave()\n    {\n        CurrentHttpContext.Value.GetOwinContext().Authentication.SignOut();\n    }\n\n"
                            + "    public void Wire(Action a) { }\n\n    public void Run() { Wire(Leave); }\n}\n";

        var changes = _codemod.Apply(Project(("Gate.cs", code)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("Leave is used other than as a call");
    }

    [Theory]
    // An OWIN context the codemod cannot map, an injected manager, and calls it does not know.
    [InlineData("public class Gate { public async Task Go(IOwinContext owin) { owin.Authentication.SignOut(); } }\n")]
    [InlineData("public class Gate { public IAuthenticationManager M { get; set; } public async Task Go() { M.SignOut(); } }\n")]
    [InlineData("public class Gate { public async Task Go() { var t = CurrentHttpContext.Value.GetOwinContext().Authentication.GetExternalAuthenticationTypes(); } }\n")]
    [InlineData("public class Gate { public async Task<object> Go() => await CurrentHttpContext.Value.GetOwinContext().Authentication.GetExternalLoginInfoAsync(); }\n")]
    public void Leaves_what_it_cannot_map(string code)
    {
        _codemod.Apply(Project(("Gate.cs", code))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Keeps_OWINs_usings_where_the_file_still_registers_OWIN_middleware()
    {
        // The provider's Configure(IAppBuilder) stays OWIN code; its SignIn moves to ASP.NET Core beside it.
        const string code = """
            using Microsoft.Owin;
            using Microsoft.Owin.Security;
            using Microsoft.Owin.Security.Cookies;
            using Owin;

            public class CookieSignOn
            {
                public void Configure(IAppBuilder app)
                {
                    app.SetDefaultSignInAsAuthenticationType(CookieAuthenticationDefaults.AuthenticationType);
                    app.UseCookieAuthentication(new CookieAuthenticationOptions { LoginPath = new PathString("/Home/LogOn") });
                }

                public async Task SignIn(ClaimsIdentity identity)
                {
                    var props = new AuthenticationProperties { IsPersistent = true };
                    CurrentHttpContext.Value.GetOwinContext().Authentication.SignIn(props, identity);
                }
            }

            """;

        var changes = _codemod.Apply(Project(("CookieSignOn.cs", code)));

        changes.Files["CookieSignOn.cs"].ShouldBe("""
            using Microsoft.Owin;
            using Microsoft.Owin.Security;
            using Microsoft.Owin.Security.Cookies;
            using Owin;
            using Microsoft.AspNetCore.Authentication;
            using System.Security.Claims;
            using AuthenticationProperties = Microsoft.AspNetCore.Authentication.AuthenticationProperties;
            using CookieAuthenticationDefaults = Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults;

            public class CookieSignOn
            {
                public void Configure(IAppBuilder app)
                {
                    app.SetDefaultSignInAsAuthenticationType(CookieAuthenticationDefaults.AuthenticationScheme);
                    app.UseCookieAuthentication(new CookieAuthenticationOptions { LoginPath = new PathString("/Home/LogOn") });
                }

                public async Task SignIn(ClaimsIdentity identity)
                {
                    var props = new AuthenticationProperties { IsPersistent = true };
                    await CurrentHttpContext.Value.SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), props);
                }
            }

            """);
    }

    [Fact]
    public void Makes_an_action_async_that_only_other_types_methods_of_its_name_are_called_like()
    {
        // repository.Create(x), FileMode.Create and nameof(Create) are not calls of the action.
        const string controller = "public class TeamController : Controller\n{\n    public ISignOn SignOn { get; set; }\n\n"
                                  + "    public ActionResult Create(string name)\n    {\n        SignOn.SignOut();\n        Repository.Create(name);\n"
                                  + "        var mode = FileMode.Create;\n        return RedirectToAction(nameof(Create));\n    }\n}\n";
        const string signOn = "public class SignOn : ISignOn\n{\n    public void SignOut()\n    {\n        CurrentHttpContext.Value.GetOwinContext().Authentication.SignOut();\n    }\n}\n";
        const string handler = "public class Handler : AuthenticationHandler<Options>\n{\n    public override async Task<bool> InvokeAsync()\n    {\n"
                               + "        Context.Authentication.SignOut();\n        return true;\n    }\n}\n";

        var changes = _codemod.Apply(Project(("TeamController.cs", controller), ("SignOn.cs", signOn), ("ISignOn.cs", "public interface ISignOn { void SignOut(); }\n"), ("Handler.cs", handler)));

        changes.Files["TeamController.cs"].ShouldNotBeNull().ShouldContain("public async Task<ActionResult> Create(string name)");
        changes.Files["TeamController.cs"]!.ShouldContain("        await SignOn.SignOut();\n");
        changes.Files.ContainsKey("Handler.cs").ShouldBeFalse();
    }

    [Fact]
    public void Awaits_in_a_method_that_is_already_async_and_reads_the_user()
    {
        const string code = "public class Gate\n{\n    public async Task Go()\n    {\n        var name = CurrentHttpContext.Value.GetOwinContext().Authentication.User.Identity.Name;\n"
                            + "        CurrentHttpContext.Value.GetOwinContext().Authentication.Challenge(\"Federation\");\n    }\n}\n";

        var changes = _codemod.Apply(Project(("Gate.cs", code)));

        changes.Files["Gate.cs"].ShouldBe("using Microsoft.AspNetCore.Authentication;\n\n"
            + "public class Gate\n{\n    public async Task Go()\n    {\n        var name = CurrentHttpContext.Value.User.Identity.Name;\n"
            + "        await CurrentHttpContext.Value.ChallengeAsync(\"Federation\");\n    }\n}\n");
    }
}
