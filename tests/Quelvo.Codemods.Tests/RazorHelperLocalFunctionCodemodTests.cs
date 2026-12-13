namespace Quelvo.Codemods.Tests;

public class RazorHelperLocalFunctionCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RazorHelperLocalFunction");
    private readonly RazorHelperLocalFunctionCodemod _codemod = new();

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
    // App_Code helpers are global: other views call them as @File.Name().
    [InlineData("App_Code/Helpers.cshtml", "@helper Badge(string text)\n{\n    <span>@text</span>\n}\n")]
    // A return inside the body would skip the function's own return.
    [InlineData("Views/Home/Index.cshtml", "@helper Badge(string text)\n{\n    if (text == null) { return; }\n    <span>@text</span>\n}\n")]
    // Braces that never close.
    [InlineData("Views/Home/Index.cshtml", "@helper Badge(string text)\n{\n    <span>@text</span>\n")]
    // Not a helper directive.
    [InlineData("Views/Home/Index.cshtml", "<p>Use @@helper in MVC 5.</p>\n")]
    [InlineData("Scripts/site.js", "// @helper Badge()\n")]
    public void Leaves_other_files_alone(string path, string content)
    {
        var file = new CodemodFile(path, content);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
