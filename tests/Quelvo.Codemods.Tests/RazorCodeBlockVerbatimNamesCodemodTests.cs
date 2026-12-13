namespace Quelvo.Codemods.Tests;

public class RazorCodeBlockVerbatimNamesCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RazorCodeBlockVerbatimNames");
    private readonly RazorCodeBlockVerbatimNamesCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Views/Plots/Index.cshtml", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Keeps_line_endings()
    {
        var before = Fixture("before.cshtml") with { Content = Fixture("before.cshtml").Content.Replace("\n", "\r\n", StringComparison.Ordinal) };

        _codemod.Apply(before).Content.ShouldBe(Fixture("after.cshtml").Content.Replace("\n", "\r\n", StringComparison.Ordinal));
    }

    [Theory]
    // Names in an expression's arguments are parsed as C# already.
    [InlineData("Views/Home/Index.cshtml", "@Html.TextBoxFor(m => m.Name, new { @class = \"wide\" })\n")]
    // Not in a code block.
    [InlineData("Views/Home/Index.cshtml", "<p>{ @id = 1 }</p>\n")]
    [InlineData("Scripts/site.js", "@{\n    var x = { @id = 1 };\n}\n")]
    public void Leaves_other_code_alone(string path, string content)
    {
        var file = new CodemodFile(path, content);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
