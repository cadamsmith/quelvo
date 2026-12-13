namespace Quelvo.Codemods.Tests;

public class ViewBeginFormCodemodTests
{
    private readonly ViewBeginFormCodemod _codemod = new();

    private static CodemodFile View(string content) => new("Views/Beds/Edit.cshtml", content);

    [Theory]
    [InlineData(
        "@using (Html.BeginForm(\"Clone\", \"Beds\", new { id = ViewBag.ID }, FormMethod.Post, new { @class = \"pure-form\" }))\n{\n}\n",
        "@using (Html.BeginForm(\"Clone\", \"Beds\", new { id = ViewBag.ID }, FormMethod.Post, false, new { @class = \"pure-form\" }))\n{\n}\n")]
    // Nested calls, commas in strings and anonymous objects.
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
    // Overloads ASP.NET Core has.
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", FormMethod.Post, new { id = \"f\" })) { }")]
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, FormMethod.Post)) { }")]
    [InlineData("@using (Html.BeginForm()) { }")]
    // A fourth argument that is not a form method.
    [InlineData("@using (Html.BeginForm(\"Save\", \"Beds\", new { id = 1 }, method, new { id = \"f\" })) { }")]
    public void Leaves_other_calls_alone(string view)
    {
        var file = View(view);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
