namespace Quelvo.Codemods.Tests;

public class NlsGlobalizationCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NlsGlobalization");

    private readonly NlsGlobalizationCodemod _codemod = new();

    private static CodemodFile Fixture(string name) => new("Harbour.Ledger.csproj", File.ReadAllText(Path.Combine(FixtureDir, name)));

    [Fact]
    public void Runs_a_web_app_on_Windows_culture_data()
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
    // An executable and a test project run too; one with no item group gets it before </Project>.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0-windows</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"MSTest.TestFramework\" Version=\"3.11.1\" />\n  </ItemGroup>\n</Project>\n")]
    public void Applies_to_every_project_that_runs(string project)
    {
        var once = _codemod.Apply(new CodemodFile("App.csproj", project));

        once.Content.ShouldContain("<RuntimeHostConfigurationOption Include=\"System.Globalization.UseNls\" Value=\"true\" />");
        once.Content.ShouldEndWith("</Project>\n");
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // A library takes the setting of the app that runs it.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n")]
    // Not yet on .NET (before tfm-bump), or not SDK-style.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net48</TargetFramework>\n  </PropertyGroup>\n</Project>\n")]
    [InlineData("<Project ToolsVersion=\"15.0\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n  </PropertyGroup>\n</Project>\n")]
    // The app already chose.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <InvariantGlobalization>true</InvariantGlobalization>\n  </PropertyGroup>\n</Project>\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <RuntimeHostConfigurationOption Include=\"System.Globalization.UseNls\" Value=\"false\" />\n  </ItemGroup>\n</Project>\n")]
    public void Leaves_other_projects_alone(string project)
    {
        var file = new CodemodFile("App.csproj", project);

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_projects_alone()
    {
        var file = new CodemodFile("Web.config", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><TargetFramework>net10.0</TargetFramework></Project>");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
