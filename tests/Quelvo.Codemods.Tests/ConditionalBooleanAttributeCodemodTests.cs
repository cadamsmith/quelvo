namespace Quelvo.Codemods.Tests;

public class ConditionalBooleanAttributeCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConditionalBooleanAttribute");

    private readonly ConditionalBooleanAttributeCodemod _codemod = new();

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
    // Not a boolean attribute, or not a literal and an empty branch.
    [InlineData("<div @(x ? \"active\" : \"\")></div>")]
    [InlineData("<option @(x ? \"selected\" : \"no\")>A</option>")]
    [InlineData("<option @(x ? Model.Selected : \"\")>A</option>")]
    // In a quoted value, in text, or the attribute is already there.
    [InlineData("<option class=\"@(x ? \"selected\" : \"\")\">A</option>")]
    [InlineData("<p>@(x ? \"selected\" : \"\")</p>")]
    [InlineData("<option selected @(x ? \"selected\" : \"\")>A</option>")]
    // An escaped @, and an expression that is not a whole conditional.
    [InlineData("<option @@(x ? \"selected\" : \"\")>A</option>")]
    [InlineData("<option @(x ? \"selected\" : \"\" + y)>A</option>")]
    public void Leaves_other_code_alone(string content)
    {
        var file = View(content);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_views_alone()
    {
        _codemod.CanApply(new CodemodFile("Helpers/Html.cs", "var s = $\"<option @(x ? \\\"selected\\\" : \\\"\\\")>\";")).ShouldBeFalse();
    }
}
