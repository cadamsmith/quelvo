namespace Quelvo.Codemods.Tests;

public class TfmBumpCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "TfmBump");
    private readonly TfmBumpCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("App.csproj", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    [InlineData("net48", "net10.0")]
    [InlineData("netcoreapp3.1", "net10.0")]
    [InlineData("net8.0-windows", "net10.0")]
    [InlineData("netstandard2.0", "netstandard2.0")]
    [InlineData("$(SharedTfm)", "$(SharedTfm)")]
    public void Bumps_only_app_frameworks(string from, string expected)
    {
        var file = new CodemodFile("Lib.csproj",
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{from}</TargetFramework></PropertyGroup></Project>");

        _codemod.Apply(file).Content.ShouldContain($"<TargetFramework>{expected}</TargetFramework>");
    }

    [Fact]
    public void Leaves_old_style_projects_and_other_files_alone()
    {
        var oldStyle = new CodemodFile("Web.csproj",
            "<Project ToolsVersion=\"15.0\"><PropertyGroup><TargetFramework>net48</TargetFramework></PropertyGroup></Project>");
        _codemod.CanApply(oldStyle).ShouldBeFalse();
        _codemod.Apply(oldStyle).ShouldBeSameAs(oldStyle);

        _codemod.CanApply(new CodemodFile("notes.txt", "<Project Sdk=\"x\" />")).ShouldBeFalse();
    }

    [Fact]
    public void Bumps_a_list_of_framework_targets_and_its_conditions()
    {
        var file = new CodemodFile("Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net462;net472</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup Condition=" '$(TargetFramework)' == 'net472' ">
                <Reference Include="System.Configuration" />
              </ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)'=='net462'">
                <Reference Include="System.Web" />
              </ItemGroup>
            </Project>
            """);

        _codemod.Apply(file).Content.ShouldBe("""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup Condition=" '$(TargetFramework)' == 'net10.0' ">
                <Reference Include="System.Configuration" />
              </ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)'=='net462'">
                <Reference Include="System.Web" />
              </ItemGroup>
            </Project>
            """);
    }

    [Fact]
    public void Bumping_a_framework_list_is_idempotent()
    {
        var once = _codemod.Apply(new CodemodFile("Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net472</TargetFrameworks></PropertyGroup></Project>"));

        once.Content.ShouldContain("<TargetFrameworks>net10.0</TargetFrameworks>");
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    [InlineData("netstandard2.0;net472")]
    [InlineData("net472;net8.0")]
    [InlineData("$(LibraryTargets)")]
    public void Leaves_mixed_target_lists_alone(string tfms)
    {
        var file = new CodemodFile("Lib.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>{tfms}</TargetFrameworks></PropertyGroup></Project>");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
