namespace Quelvo.Codemods.Tests;

public class PartialAsyncCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "PartialAsync");

    private readonly PartialAsyncCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Views/Beds/Index.cshtml", File.ReadAllText(Path.Combine(FixtureDir, name)));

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

    [Theory]
    [InlineData("""@Html.Partial("_Row", row, new ViewDataDictionary(ViewData))""", """@await Html.PartialAsync("_Row", row, new ViewDataDictionary(ViewData))""")]
    // Inside a templated delegate: ASP.NET Core compiles templates to async lambdas.
    [InlineData("""@<text>@Html.Partial("_Tab", Model)</text>,""", """@<text>@await Html.PartialAsync("_Tab", Model)</text>,""")]
    // In an attribute value, and before text that is not a member access.
    [InlineData("""<div title="@Html.Partial("_Hint")">""", """<div title="@await Html.PartialAsync("_Hint")">""")]
    [InlineData("""@Html.Partial("_End"). Done.""", """@await Html.PartialAsync("_End"). Done.""")]
    // Statements after other statements, and with whitespace before the semicolon.
    [InlineData("""@{ var pager = Model.Pager; Html.RenderPartial("_Pager", pager) ; }""", """@{ var pager = Model.Pager; await Html.RenderPartialAsync("_Pager", pager) ; }""")]
    [InlineData("@{ if (x) { } Html.RenderPartial(\"_A\"); }", "@{ if (x) { } await Html.RenderPartialAsync(\"_A\"); }")]
    public void Rewrites(string before, string after)
    {
        _codemod.Apply(View(before)).Content.ShouldBe(after);
    }

    [Theory]
    // Already async.
    [InlineData("""@await Html.PartialAsync("_Row", row)""")]
    [InlineData("""@{ await Html.RenderPartialAsync("_Pager"); }""")]
    [InlineData("""<partial name="_Row" model="row" />""")]
    // Escaped `@`, and an e-mail address.
    [InlineData("""<code>@@Html.Partial("_Row")</code>""")]
    [InlineData("""<p>beds@Html.Partial("_Domain")</p>""")]
    // `await` would apply to the whole chain.
    [InlineData("""@Html.Partial("_Row").ToHtmlString()""")]
    [InlineData("""@Html.Partial("_Row")[0]""")]
    [InlineData("""@Html.Partial("_Row")?.ToString()""")]
    // Not a whole implicit expression or statement.
    [InlineData("""@(Html.Partial("_Row"))""")]
    [InlineData("""@Html.Raw(Html.Partial("_Row"))""")]
    [InlineData("""@{ var row = Html.Partial("_Row"); }""")]
    [InlineData("""@{ if (Model.ShowPager) Html.RenderPartial("_Pager"); }""")]
    [InlineData("""@{ Html.RenderPartial("_Pager") }""")]
    [InlineData("""@{ Html.Partial("_Row"); }""")]
    [InlineData("""<p>Call Html.RenderPartial("_Pager"); here.</p>""")]
    // `@Html.RenderPartial` returns void and never compiled in MVC 5.
    [InlineData("""@Html.RenderPartial("_Pager")""")]
    // Other receivers and helpers.
    [InlineData("""@{ this.Html.RenderPartial("_Pager"); }""")]
    [InlineData("""@MyHtml.Partial("_Row")""")]
    [InlineData("""@Html.Action("Menu", "Nav")""")]
    [InlineData("""@{ Html.RenderAction("Menu", "Nav"); }""")]
    // Argument list Roslyn cannot parse cleanly.
    [InlineData("""@Html.Partial("_Row", @<p>Hi</p>)""")]
    [InlineData("""@Html.Partial("_Row", Model""")]
    public void Leaves_other_calls_alone(string razor)
    {
        var file = View(razor);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_functions_and_helper_blocks_alone()
    {
        var file = View(
            """
            @functions {
                void Pager() { Html.RenderPartial("_Pager"); }
            }
            @helper Row(object row) {
                @Html.Partial("_Row", row)
            }
            @Html.Partial("_After")
            """);

        _codemod.Apply(file).Content.ShouldBe(
            """
            @functions {
                void Pager() { Html.RenderPartial("_Pager"); }
            }
            @helper Row(object row) {
                @Html.Partial("_Row", row)
            }
            @await Html.PartialAsync("_After")
            """);
    }

    [Fact]
    public void Leaves_other_file_types_alone()
    {
        var helper = new CodemodFile("Helpers/RowHelpers.cs",
            """
            public static class RowHelpers
            {
                public static MvcHtmlString Row(this HtmlHelper Html) => Html.Partial("_Row");
            }
            """);
        var aspx = new CodemodFile("Views/Beds/Index.aspx", """<% Html.RenderPartial("_Pager"); %>""");

        _codemod.CanApply(helper).ShouldBeFalse();
        _codemod.Apply(helper).ShouldBeSameAs(helper);
        _codemod.CanApply(aspx).ShouldBeFalse();
        _codemod.CanApply(View("<p>No partials here.</p>")).ShouldBeFalse();
    }
}
