namespace Quelvo.Codemods.Tests;

public class LangVersionFloorCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LangVersionFloor");
    private readonly LangVersionFloorCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Harbor.Core.csproj", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Project(string version) =>
        new("Lib.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><LangVersion>{version}</LangVersion></PropertyGroup></Project>");

    [Fact]
    public void Rewrites_before_fixture_into_after_fixture()
    {
        _codemod.Apply(Fixture("before.csproj")).Content.ShouldBe(Fixture("after.csproj").Content);
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Fixture("before.csproj"));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    [InlineData("7.3")]
    [InlineData("7")]
    [InlineData("5")]
    [InlineData("ISO-2")]
    [InlineData("8.0")]
    [InlineData("11")]
    public void Raises_a_pin_below_the_floor(string version)
    {
        _codemod.Apply(Project(version)).Content.ShouldContain("<LangVersion>12.0</LangVersion>");
    }

    [Theory]
    [InlineData("12")]
    [InlineData("12.0")]
    [InlineData("13.0")]
    [InlineData("latest")]
    [InlineData("latestMajor")]
    [InlineData("default")]
    [InlineData("preview")]
    [InlineData("$(SharedLangVersion)")]
    public void Leaves_pins_at_or_above_the_floor_and_keywords(string version)
    {
        var file = Project(version);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_old_style_projects_and_projects_without_a_pin_alone()
    {
        var oldStyle = new CodemodFile("Web.csproj", "<Project ToolsVersion=\"15.0\"><PropertyGroup><LangVersion>7.3</LangVersion></PropertyGroup></Project>");
        _codemod.CanApply(oldStyle).ShouldBeFalse();
        _codemod.Apply(oldStyle).ShouldBeSameAs(oldStyle);

        var unpinned = new CodemodFile("Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup /></Project>");
        _codemod.Apply(unpinned).ShouldBeSameAs(unpinned);
    }
}
