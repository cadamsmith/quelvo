namespace Quelvo.Codemods.Tests;

public class PackageMapCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "PackageMap");

    private readonly PackageMapCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Garden.Web.csproj", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Project(params string[] items) =>
        new("Garden.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n{string.Concat(items.Select(i => $"    {i}\n"))}  </ItemGroup>\n</Project>\n");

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

    [Fact]
    public void Moves_ELMAH_to_ElmahCoreEx_and_drops_the_dotnet_4_0_back_ports()
    {
        var file = Project(
            """<PackageReference Include="elmah.corelibrary" Version="1.2.2" />""",
            """<PackageReference Include="Microsoft.Net.Http" Version="2.2.29" />""",
            """<PackageReference Include="Microsoft.Bcl" Version="1.1.10" />""",
            """<PackageReference Include="Microsoft.Bcl.Build" Version="1.0.21" />""");

        _codemod.Apply(file).Content.ShouldBe(Project(
            """<PackageReference Include="ElmahCoreEx" Version="3.0.0" />""",
            """<PackageReference Include="System.Security.Cryptography.Pkcs" Version="10.0.16" />""").Content);
    }

    [Fact]
    public void Keeps_PDFsharps_version_and_pins_the_patched_System_Drawing_Common()
    {
        var file = Project(
            """<PackageReference Include="PDFsharp" Version="1.50.5147" />""",
            """<PackageReference Include="PDFsharp-MigraDoc" Version="1.50.5147" />""");

        _codemod.Apply(file).Content.ShouldBe(Project(
            """<PackageReference Include="PDFsharp" Version="1.50.5147" />""",
            """<PackageReference Include="System.Drawing.Common" Version="10.0.16" />""",
            """<PackageReference Include="PDFsharp-MigraDoc" Version="1.50.5147" />""").Content);
    }

    [Fact]
    public void Pins_Pkcs_once_when_both_EF6_and_ELMAH_need_it()
    {
        var file = Project(
            """<PackageReference Include="EntityFramework" Version="6.2.0" />""",
            """<PackageReference Include="elmah.corelibrary" Version="1.2.2" />""");

        var content = _codemod.Apply(file).Content;
        content.Split("System.Security.Cryptography.Pkcs").Length.ShouldBe(2);
    }

    [Fact]
    public void Drops_the_old_integration_when_the_replacement_is_already_there()
    {
        var file = Project(
            """<PackageReference Include="Autofac" Version="9.0.0" />""",
            """<PackageReference Include="Autofac.Extensions.DependencyInjection" Version="11.0.2" />""",
            """<PackageReference Include="Autofac.Mvc5" Version="6.1.0" />""");

        _codemod.Apply(file).Content.ShouldBe(Project(
            """<PackageReference Include="Autofac.Extensions.DependencyInjection" Version="11.0.2" />""").Content);
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var file = new CodemodFile("Garden.csproj",
            "<Project>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"WebGrease\" Version=\"1.6.0\" />\r\n    <PackageReference Include=\"log4net\" Version=\"2.0.8\" />\r\n  </ItemGroup>\r\n</Project>\r\n");

        _codemod.Apply(file).Content.ShouldBe(
            "<Project>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"log4net\" Version=\"3.6.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n");
    }

    [Fact]
    public void Adds_no_versions_under_central_package_management()
    {
        var file = Project("""<PackageReference Include="EntityFramework" />""");

        _codemod.Apply(file).Content.ShouldBe(Project(
            """<PackageReference Include="EntityFramework" />""",
            """<PackageReference Include="Microsoft.EntityFramework.SqlServer" />""",
            """<PackageReference Include="System.Security.Cryptography.Pkcs" />""").Content);
    }

    [Fact]
    public void Raises_Newtonsoft_Json_below_the_advisory_fix()
    {
        _codemod.Apply(Project("""<PackageReference Include="Newtonsoft.Json" Version="12.0.1" />""")).Content
            .ShouldBe(Project("""<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />""").Content);
    }

    private const string Nunit2 = """<PackageReference Include="NUnit" Version="2.6.4" />""";
    private const string TestSdk = """<PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />""";
    private const string Adapter = """<PackageReference Include="NUnit3TestAdapter" Version="5.0.0" />""";

    [Fact]
    public void Raises_NUnit_2_to_3_and_adds_what_dotnet_test_needs_to_run_it()
    {
        _codemod.Apply(Project(Nunit2)).Content
            .ShouldBe(Project("""<PackageReference Include="NUnit" Version="3.14.0" />""", TestSdk, Adapter).Content);
    }

    [Fact]
    public void Keeps_a_newer_NUnit_and_adds_only_what_is_missing()
    {
        const string nunit4 = """<PackageReference Include="NUnit" Version="4.3.2" />""";
        const string newerAdapter = """<PackageReference Include="NUnit3TestAdapter" Version="5.1.0" />""";

        _codemod.Apply(Project(nunit4, newerAdapter)).Content.ShouldBe(Project(nunit4, TestSdk, newerAdapter).Content);
    }

    [Fact]
    public void Raises_MSTest_to_its_last_3x_and_adds_the_test_sdk()
    {
        _codemod.Apply(Project("""<PackageReference Include="MSTest.TestAdapter" Version="2.1.2" />""",
                """<PackageReference Include="MSTest.TestFramework" Version="2.1.2" />""")).Content
            .ShouldBe(Project("""<PackageReference Include="MSTest.TestAdapter" Version="3.11.1" />""",
                """<PackageReference Include="MSTest.TestFramework" Version="3.11.1" />""", TestSdk).Content);
    }

    [Theory]
    // Bonobo Git Server's four, in its order and with Core first.
    [InlineData("System.Data.SQLite", "System.Data.SQLite.Core")]
    [InlineData("System.Data.SQLite.Core", "System.Data.SQLite")]
    public void Moves_SQLite_to_2_with_its_native_library(string first, string second)
    {
        var project = Project($"""<PackageReference Include="{first}" Version="1.0.104.0" />""",
            $"""<PackageReference Include="{second}" Version="1.0.104.0" />""",
            """<PackageReference Include="System.Data.SQLite.EF6" Version="1.0.104.0" />""",
            """<PackageReference Include="System.Data.SQLite.Linq" Version="1.0.104.0" />""");

        var once = _codemod.Apply(project);

        once.Content.ShouldBe(Project("""<PackageReference Include="System.Data.SQLite" Version="2.0.3" />""",
            """<PackageReference Include="SQLitePCLRaw.lib.e_sqlite3" Version="3.53.3" />""",
            """<PackageReference Include="System.Data.SQLite.EF6" Version="2.0.3" />""").Content);
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Fact]
    public void Raising_NUnit_is_idempotent()
    {
        var once = _codemod.Apply(Project(Nunit2));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Fact]
    public void Leaves_a_test_project_that_already_runs_alone()
    {
        var file = Project("""<PackageReference Include="NUnit" Version="3.14.0" />""",
            """<PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.0.0" />""", """<PackageReference Include="NUnit3TestAdapter" Version="4.2.1" />""");
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Drops_mvc5_era_add_ons_and_the_satellites_of_dropped_packages()
    {
        var file = Project(
            """<PackageReference Include="FluentValidation" Version="7.4.0" />""",
            """<PackageReference Include="FluentValidation.Mvc5" Version="7.4.0" />""",
            """<PackageReference Include="MvcContrib.Mvc3.TestHelper-ci" Version="3.0.100" />""",
            """<PackageReference Include="Microsoft.AspNet.Mvc.Futures" Version="5.0.0" />""",
            """<PackageReference Include="BundleTransformer.SassAndScss" Version="1.12.1" />""",
            """<PackageReference Include="Microsoft.AspNet.Razor.de" Version="3.2.7" />""",
            """<PackageReference Include="Microsoft.AspNet.Mvc.zh-Hans" Version="5.2.7" />""");

        var once = _codemod.Apply(file);

        once.Content.ShouldBe(Project("""<PackageReference Include="FluentValidation" Version="7.4.0" />""").Content);
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // A satellite of a package that is kept, and a name that only looks like one.
    [InlineData("""<PackageReference Include="log4net.de" Version="3.6.0" />""")]
    [InlineData("""<PackageReference Include="Garden.Data.io" Version="1.0.0" />""")]
    // An app's own toolkit on MVC 5 is ported, not dropped.
    [InlineData("""<PackageReference Include="UcdArch.Mvc" Version="5.1.1.167" />""")]
    // Not in the map, or the replacement's group is absent: a library using Autofac or the AI base SDK keeps it.
    [InlineData("""<PackageReference Include="Autofac" Version="6.1.0" />""")]
    [InlineData("""<PackageReference Include="Microsoft.ApplicationInsights" Version="2.9.1" />""")]
    // Never lowered; a version that is not a plain number is not touched.
    [InlineData("""<PackageReference Include="log4net" Version="3.7.0" />""")]
    [InlineData("""<PackageReference Include="Newtonsoft.Json" Version="13.0.4" />""")]
    [InlineData("""<PackageReference Include="log4net" Version="$(Log4NetVersion)" />""")]
    [InlineData("""<PackageReference Include="log4net" Version="[2.0.8,3.0)" />""")]
    public void Leaves_other_references_alone(string item)
    {
        var file = Project(item);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_other_files_alone()
    {
        var config = new CodemodFile("packages.config", """<packages><package id="WebGrease" version="1.6.0" /></packages>""");
        _codemod.CanApply(config).ShouldBeFalse();
        _codemod.Apply(config).ShouldBeSameAs(config);

        _codemod.CanApply(new CodemodFile("Garden.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />")).ShouldBeFalse();
    }
}
