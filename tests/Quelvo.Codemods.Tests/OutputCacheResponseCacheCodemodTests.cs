namespace Quelvo.Codemods.Tests;

public class OutputCacheResponseCacheCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "OutputCacheResponseCache");
    private readonly OutputCacheResponseCacheCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/TideController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    [Fact]
    public void Rewrites_before_fixture_into_after_fixture()
    {
        _codemod.Apply(Fixture("before.cs")).Content.ShouldBe(Fixture("after.cs").Content);
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Fixture("before.cs"));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // ASP.NET Core refuses a cacheable ResponseCache with no Duration at startup.
    [InlineData("class C { [OutputCache(VaryByParam = \"none\")] void M() { } }\n")]
    // Server-side features with no header counterpart.
    [InlineData("class C { [OutputCache(Duration = 60, VaryByCustom = \"user\")] void M() { } }\n")]
    [InlineData("class C { [OutputCache(Duration = 60, SqlDependency = \"db:Tides\")] void M() { } }\n")]
    // A location from a variable.
    [InlineData("class C { [OutputCache(Duration = 60, Location = Where)] void M() { } }\n")]
    public void Leaves_what_has_no_header_counterpart(string code)
    {
        var file = new CodemodFile("C.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Keeps_the_web_ui_using_while_the_file_still_needs_it()
    {
        var file = new CodemodFile("C.cs", "using System.Web.UI;\nclass C { [OutputCache(Duration = 5)] void M() { } Page P; }\n");

        _codemod.Apply(file).Content.ShouldContain("using System.Web.UI;");
    }
}
