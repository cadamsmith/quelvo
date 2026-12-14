namespace Quelvo.Codemods.Tests;

public class ViewBeginFormCodemodTests
{
    private readonly ViewBeginFormCodemod _codemod = new();

    private static CodemodFile View(string content) => new("Views/Beds/Edit.cshtml", content);

    [Theory]
    [InlineData(
        "@using (Html.BeginForm(\"Clone\", \"Beds\", new { id = ViewBag.ID }, FormMethod.Post, new { @class = \"pure-form\" }))\n{\n}\n",
        "@using (Html.BeginForm(\"Clone\", \"Beds\", new { id = ViewBag.ID }, FormMethod.Post, false, new { @class = \"pure-form\" }))\n{\n}\n")]
    // Nested calls, commas in strings and anonymous objects; GET too, since the call compiles only with the argument.
    [InlineData(
        "@using (Html.BeginForm(\"Move\", \"Beds\", new { from = Model.Get(1, 2), to = \"a,b\" }, System.Web.Mvc.FormMethod.Get, new { title = \"x, y\" })) { }",
        "@using (Html.BeginForm(\"Move\", \"Beds\", new { from = Model.Get(1, 2), to = \"a,b\" }, System.Web.Mvc.FormMethod.Get, false, new { title = \"x, y\" })) { }")]
    public void Passes_no_antiforgery_before_the_attributes(string view, string expected)
    {
        var once = _codemod.Apply(View(view));

        once.Content.ShouldBe(expected);
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // Each MVC 5 overload, with MVC 5's defaults for what it leaves out.
    [InlineData("Html.BeginForm()", "Html.BeginForm(antiforgery: false)")]
    [InlineData("Html.BeginForm(new { id = 1 })", "Html.BeginForm(null, null, new { id = 1 }, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginForm(\"Save\", \"Beds\")", "Html.BeginForm(\"Save\", \"Beds\", null, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginForm(\"Save\", \"Beds\", new { id = 1 })", "Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginForm(\"Save\", \"Beds\", FormMethod.Post)", "Html.BeginForm(\"Save\", \"Beds\", null, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, FormMethod.Post)", "Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, FormMethod.Post, false, null)")]
    // Bonobo's repository list.
    [InlineData("Html.BeginForm(null, null, FormMethod.Post, new { @class = \"pure-form\" })", "Html.BeginForm(null, null, null, FormMethod.Post, false, new { @class = \"pure-form\" })")]
    [InlineData("Html.BeginRouteForm(\"Bed\")", "Html.BeginRouteForm(\"Bed\", null, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginRouteForm(\"Bed\", new { id = 1 })", "Html.BeginRouteForm(\"Bed\", new { id = 1 }, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginRouteForm(\"Bed\", FormMethod.Post)", "Html.BeginRouteForm(\"Bed\", null, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginRouteForm(\"Bed\", new { id = 1 }, FormMethod.Post)", "Html.BeginRouteForm(\"Bed\", new { id = 1 }, FormMethod.Post, false, null)")]
    [InlineData("Html.BeginRouteForm(\"Bed\", FormMethod.Post, new { id = \"f\" })", "Html.BeginRouteForm(\"Bed\", null, FormMethod.Post, false, new { id = \"f\" })")]
    [InlineData("Html.BeginRouteForm(\"Bed\", new { id = 1 }, FormMethod.Post, new { id = \"f\" })", "Html.BeginRouteForm(\"Bed\", new { id = 1 }, FormMethod.Post, false, new { id = \"f\" })")]
    public void Renders_no_token_MVC_5_did_not_render(string call, string expected)
    {
        var once = _codemod.Apply(View($"@using ({call})\n{{\n}}\n"));

        once.Content.ShouldBe($"@using ({expected})\n{{\n}}\n");
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // GET forms render no token either way.
    [InlineData("@using (Html.BeginForm(\"Find\", \"Beds\", FormMethod.Get)) { }")]
    [InlineData("@using (Html.BeginRouteForm(\"Bed\", FormMethod.Get)) { }")]
    // Already ASP.NET Core's: named arguments or the full list.
    [InlineData("@using (Html.BeginForm(antiforgery: true)) { }")]
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", null, FormMethod.Post, true, null)) { }")]
    // Arguments the text cannot place: a method that is a variable, route values that are a variable.
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, method, new { id = \"f\" })) { }")]
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", values)) { }")]
    [InlineData("@using (Html.BeginForm(values)) { }")]
    public void Leaves_other_calls_alone(string view)
    {
        var file = View(view);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_views_alone()
    {
        var file = new CodemodFile("Helpers/Forms.cs", "Html.BeginForm();");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
