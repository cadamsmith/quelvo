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
    [InlineData("<body class=\"@HttpContext.Current.Request.RequestContext.RouteData.Values[\"controller\"].ToString()\">", "<body class=\"@ViewContext.RouteData.Values[\"controller\"].ToString()\">")]
    [InlineData("@{ var action = Request.RequestContext.RouteData.Values[\"action\"]; }", "@{ var action = ViewContext.RouteData.Values[\"action\"]; }")]
    [InlineData("@ViewContext.RequestContext.RouteData.Values[\"id\"]", "@ViewContext.RouteData.Values[\"id\"]")]
    public void Reads_the_route_data_from_the_view_context(string view, string expected)
    {
        var once = _codemod.Apply(View(view));

        once.Content.ShouldBe(expected);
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

    [Theory]
    // In markup an @ stays a Razor expression, even after a comma, a parenthesis or a bracket.
    [InlineData("<p>Hello, @Request.QueryString[\"name\"]</p>", "<p>Hello, @((string)Context.Request.Query[\"name\"])</p>")]
    [InlineData("<p>(@Request.Path)</p>", "<p>(@((Context.Request.PathBase + Context.Request.Path).Value))</p>")]
    [InlineData("<a title=\"[@Request.RawUrl]\">x</a>", "<a title=\"[@(Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedPathAndQuery(Context.Request))]\">x</a>")]
    [InlineData("<script>var page = @Request.QueryString[\"page\"];</script>", "<script>var page = @((string)Context.Request.Query[\"page\"]);</script>")]
    [InlineData("@Html.Raw(\"a\") (@Request.HttpMethod)", "@Html.Raw(\"a\") (@Context.Request.Method)")]
    // Inside an @ expression's open parenthesis, @Request is a C# verbatim identifier.
    [InlineData("@Html.Link(\"x\", new { ReturnUrl = @Request.Url.ToString()})", "@Html.Link(\"x\", new { ReturnUrl = (new System.Uri(Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedUrl(Context.Request))).ToString()})")]
    public void Keeps_the_at_sign_only_in_markup(string before, string after)
    {
        _codemod.Apply(View(before)).Content.ShouldBe(after);
    }

    [Fact]
    public void Leaves_files_that_are_not_views_alone()
    {
        _codemod.CanApply(new CodemodFile("Controllers/HomeController.cs", "var x = Request.RawUrl;")).ShouldBeFalse();
    }
}
