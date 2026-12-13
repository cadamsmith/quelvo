namespace Quelvo.Codemods.Tests;

public class ViewRequestMembersCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ViewRequestMembers");

    private readonly ViewRequestMembersCodemod _codemod = new();

    private static CodemodFile Fixture(string name) => new("Views/Berths/Index.cshtml", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile View(string content) => new("Views/Home/Index.cshtml", content);

    [Fact]
    public void Rewrites_before_fixture_into_after_fixture()
    {
        _codemod.Apply(Fixture("before.cshtml")).Content.ShouldBe(Fixture("after.cshtml").Content);
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Fixture("before.cshtml"));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // Another object's Request, a longer name, and members without an exact match.
    [InlineData("@Model.Request.QueryString[\"x\"]")]
    [InlineData("@MyRequest.RawUrl")]
    [InlineData("@Request.UrlReferrer.AbsoluteUri")]
    [InlineData("@Request.PathInfo")]
    // Whole collections change type, a computed key is read once, and System.Web's own methods.
    [InlineData("@{ vm.Add(Request.Form); }")]
    [InlineData("@{ var all = Request.Form; }")]
    [InlineData("@Request.ServerVariables[key]")]
    [InlineData("@Request[keys[i]]")]
    [InlineData("@Request.MapPath(\"~/x\")")]
    [InlineData("@Model.Request.Form[\"x\"]")]
    [InlineData("@Model.Request[\"x\"]")]
    // A cookie used as the HttpCookie it was, and an escaped @.
    [InlineData("@Request.Cookies[\"x\"].Expires")]
    [InlineData("@{ var c = Request.Cookies[\"x\"]; }")]
    [InlineData("<p>user@@Request.RawUrl</p>")]
    // A view with its own Request.
    [InlineData("@inject Harbor.RequestInfo Request\n@Request.RawUrl")]
    [InlineData("@{ var Request = Model.Request; }\n@Request.RawUrl")]
    public void Leaves_other_code_alone(string content)
    {
        var file = View(content);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_views_alone()
    {
        _codemod.CanApply(new CodemodFile("Controllers/HomeController.cs", "var x = Request.RawUrl;")).ShouldBeFalse();
    }
}
