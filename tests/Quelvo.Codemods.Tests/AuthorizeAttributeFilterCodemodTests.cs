namespace Quelvo.Codemods.Tests;

public class AuthorizeAttributeFilterCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AuthorizeAttributeFilter");
    private const string ProjectFile = "Harbour.Portal.Web.csproj";
    private const string Path1 = "Filters/AccessFilters.cs";

    private readonly AuthorizeAttributeFilterCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
        files[ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";
        return files;
    }

    private static ProjectSnapshot Project(params (string Path, string Code)[] files) =>
        new(ProjectFile, files.Append((ProjectFile, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n")).ToDictionary(f => f.Item1, f => f.Item2, StringComparer.Ordinal));

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before")));

        changes.Files.Keys.ShouldBe([Path1]);
        changes.Files[Path1].ShouldBe(Folder("after")[Path1]);
        changes.Notes.Count.ShouldBe(2);
        changes.Notes.ShouldAllBe(n => n.Contains("is now an authorization filter (ADR 0125)", StringComparison.Ordinal));
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = new Dictionary<string, string>(Folder("before")) { [Path1] = Folder("after")[Path1] };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Keeps_an_own_OnAuthorization_and_translates_its_base_call_and_its_subclasses()
    {
        var before = Folder("OnAuthorization/before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        foreach (var (path, text) in Folder("OnAuthorization/after").Where(f => f.Key != ProjectFile))
        {
            changes.Files[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count(n => n.Contains("(ADR 0177)", StringComparison.Ordinal)).ShouldBe(3);
    }

    [Fact]
    public void Converting_an_own_OnAuthorization_is_idempotent()
    {
        var before = Folder("OnAuthorization/before");
        var once = before.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        foreach (var (path, text) in _codemod.Apply(new ProjectSnapshot(ProjectFile, before)).Files)
        {
            once[path] = text!;
        }

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_class_whose_subclass_overrides_an_OnAuthorization_it_does_not_have()
    {
        var changes = _codemod.Apply(Project(
            ("A.cs", "public class A : AuthorizeAttribute { protected override bool AuthorizeCore(HttpContextBase c) { return true; } }\n"),
            ("B.cs", "public class B : A { public override void OnAuthorization(AuthorizationContext c) { base.OnAuthorization(c); } }\n")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("a subclass overrides its authorization");
    }

    [Fact]
    public void A_sealed_class_gets_a_public_OnAuthorization_and_a_private_base_check()
    {
        var code = "public sealed class A : AuthorizeAttribute\n{\n    public override void OnAuthorization(AuthorizationContext c)\n    {\n        base.OnAuthorization(c);\n    }\n}\n";

        var text = _codemod.Apply(Project(("A.cs", code))).Files["A.cs"].ShouldNotBeNull();

        text.ShouldContain("    public void OnAuthorization(AuthorizationFilterContext c)\n    {\n        AuthorizeAttributeOnAuthorization(c);\n    }\n");
        text.ShouldContain("    private void AuthorizeAttributeOnAuthorization(AuthorizationFilterContext filterContext)\n");
    }

    [Theory]
    [InlineData("public override void OnAuthorization(AuthorizationContext filterContext) { } public override object TypeId => 1;", "it declares a member AuthorizeAttribute had")]
    [InlineData("public A() { Roles = \"Admin\"; }", "it uses AuthorizeAttribute's Roles")]
    [InlineData("protected override bool AuthorizeCore(HttpContextBase c) { return base.AuthorizeCore(c) && Users.Length > 0; }", "it uses AuthorizeAttribute's Users")]
    [InlineData("protected override void HandleUnauthorizedRequest(AuthorizationContext f) { base.OnAuthorization(f); }", "it calls base.OnAuthorization")]
    [InlineData("protected override bool AuthorizeCore(System.Web.HttpContext c) { return true; }", "it overrides AuthorizeCore")]
    public void Leaves_a_subclass_it_cannot_convert_with_a_note(string member, string reason)
    {
        var code = "using System.Web.Mvc;\npublic class A : AuthorizeAttribute\n{\n    " + member + "\n}\n";

        var changes = _codemod.Apply(Project(("A.cs", code)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("A is left as a subclass of AuthorizeAttribute: " + reason);
    }

    [Fact]
    public void Leaves_a_class_whose_subclass_overrides_its_authorization()
    {
        var changes = _codemod.Apply(Project(
            ("A.cs", "public abstract class A : AuthorizeAttribute { protected override bool AuthorizeCore(HttpContextBase c) { return true; } }\n"),
            ("B.cs", "public class B : A { protected override bool AuthorizeCore(HttpContextBase c) { return false; } }\n")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("a subclass overrides its authorization");
    }

    [Fact]
    public void Gives_a_subclass_without_overrides_the_signed_in_check_and_a_challenge()
    {
        var changes = _codemod.Apply(Project(("A.cs", "public class A : AuthorizeAttribute\n{\n}\n")));

        var text = changes.Files["A.cs"].ShouldNotBeNull();
        text.ShouldEndWith("""
            public class A : Attribute, IAuthorizationFilter
            {
                public void OnAuthorization(AuthorizationFilterContext filterContext)
                {
                    // As MVC 5's AuthorizeAttribute did (ADR 0125): [AllowAnonymous] skips the check; a refused request is handled.
                    if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
                    {
                        return;
                    }

                    if (filterContext.HttpContext.User.Identity?.IsAuthenticated != true)
                    {
                        filterContext.Result = new ChallengeResult();
                    }
                }
            }

            """);
    }

    [Theory]
    [InlineData("new JsonResult { Data = x }")]
    [InlineData("new JsonResult { Data = x, JsonRequestBehavior = JsonRequestBehavior.DenyGet }")]
    public void Leaves_a_JsonResult_that_refused_GET(string json)
    {
        var code = "public class A : AuthorizeAttribute\n{\n    protected override void HandleUnauthorizedRequest(AuthorizationContext f)\n    {\n        f.Result = " + json + ";\n    }\n}\n";

        _codemod.Apply(Project(("A.cs", code))).Files["A.cs"].ShouldNotBeNull().ShouldContain("f.Result = " + json + ";");
    }

    [Fact]
    public void Leaves_Web_API_and_ASP_NET_Core_attributes()
    {
        _codemod.Apply(Project(("A.cs", "[Authorize] public class HomeController : Controller { }\n"))).ShouldBeSameAs(ProjectChanges.None);
    }
}
