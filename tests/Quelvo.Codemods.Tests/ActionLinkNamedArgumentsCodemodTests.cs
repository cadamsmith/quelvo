namespace Quelvo.Codemods.Tests;

public class ActionLinkNamedArgumentsCodemodTests
{
    private static readonly string FixtureDir =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "ActionLinkNamedArguments");

    private readonly ActionLinkNamedArgumentsCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Views/Plants/Index.cshtml", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile View(string razor) => new("Views/Shared/_Nav.cshtml", razor);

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

    [Fact]
    public void Rewrites_helper_code_in_cs_files()
    {
        var file = new CodemodFile("Helpers/NavHelpers.cs",
            """
            public static class NavHelpers
            {
                public static IHtmlString Home(this HtmlHelper html) =>
                    html.ActionLink("Home", "Index", null, new { @class = "nav-link" });
            }
            """);

        _codemod.Apply(file).Content.ShouldContain(
            """html.ActionLink("Home", "Index", routeValues: null, htmlAttributes: new { @class = "nav-link" });""");
    }

    [Fact]
    public void Rewrites_this_Html_and_calls_on_one_line()
    {
        var file = View("""@this.Html.ActionLink("A", "a", null, new { id = "x" }) @Html.ActionLink("B", "b", null, attrs)""");

        _codemod.Apply(file).Content.ShouldBe(
            """@this.Html.ActionLink("A", "a", routeValues: null, htmlAttributes: new { id = "x" }) @Html.ActionLink("B", "b", routeValues: null, htmlAttributes: attrs)""");
    }

    [Theory]
    // Same overload in MVC 5 and ASP.NET Core.
    [InlineData("""@Html.ActionLink("Home", "Index")""")]
    [InlineData("""@Html.ActionLink("Home", "Index", null)""")]
    [InlineData("""@Html.ActionLink("Edit", "Edit", new { id = 1 }, new { @class = "btn" })""")]
    [InlineData("""@Html.ActionLink("Edit", "Edit", "Plants", null, new { @class = "btn" })""")]
    [InlineData("""@Html.ActionLink("Edit", "Edit", (object)null, new { @class = "btn" })""")]
    // Already named.
    [InlineData("""@Html.ActionLink("Add", "Create", routeValues: null, htmlAttributes: new { @class = "btn" })""")]
    // Not an HtmlHelper call.
    [InlineData("""@Ajax.ActionLink("Load", "List", null, new AjaxOptions { UpdateTargetId = "list" })""")]
    [InlineData("""@MyHtml.ActionLink("Add", "Create", null, new { @class = "btn" })""")]
    [InlineData("""@Html.RouteLink("Add", "Create", null, new { @class = "btn" })""")]
    // Argument list Roslyn cannot parse cleanly.
    [InlineData("""@Html.ActionLink("Add", "Create", null, new { @class = "btn" """)]
    public void Leaves_other_calls_alone(string razor)
    {
        var file = View(razor);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_other_file_types_alone()
    {
        var aspx = new CodemodFile("Views/Plants/Index.aspx",
            """<%: Html.ActionLink("Add", "Create", null, new { @class = "btn" }) %>""");

        _codemod.CanApply(aspx).ShouldBeFalse();
        _codemod.Apply(aspx).ShouldBeSameAs(aspx);
        _codemod.CanApply(View("<p>No links here.</p>")).ShouldBeFalse();
    }
}
