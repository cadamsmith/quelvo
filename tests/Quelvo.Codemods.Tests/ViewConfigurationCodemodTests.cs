namespace Quelvo.Codemods.Tests;

public class ViewConfigurationCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ViewConfiguration");
    private readonly ViewConfigurationCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Views/Berth/Index.cshtml", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Puts_the_inject_first_in_a_view_without_directives_and_keeps_line_endings()
    {
        var file = new CodemodFile("Views/A.cshtml", "<p>@ConfigurationManager.AppSettings[\"A\"]</p>\r\n");

        _codemod.Apply(file).Content.ShouldBe("@inject Microsoft.Extensions.Configuration.IConfiguration Configuration\r\n<p>@Configuration[\"A\"]</p>\r\n");
    }

    [Fact]
    public void Keeps_a_byte_order_mark_first_and_ignores_Configuration_in_a_script_string()
    {
        var file = new CodemodFile("Views/A.cshtml",
            "\uFEFF@using System.Web.Configuration\n<script>var d = w['Configuration']; d.key = '@WebConfigurationManager.AppSettings[\"Key\"]';</script>\n");

        _codemod.Apply(file).Content.ShouldBe(
            "\uFEFF@inject Microsoft.Extensions.Configuration.IConfiguration Configuration\n<script>var d = w['Configuration']; d.key = '@Configuration[\"Key\"]';</script>\n");
    }

    [Fact]
    public void Keeps_the_usings_while_the_view_still_names_ConfigurationManager()
    {
        var file = new CodemodFile("Views/A.cshtml",
            "@using System.Configuration\n<p>@ConfigurationManager.AppSettings[\"A\"]</p>\n<p>@ConfigurationManager.ConnectionStrings[\"Db\"]</p>\n");

        var text = _codemod.Apply(file).Content;

        text.ShouldContain("@using System.Configuration\n");
        text.ShouldContain("@Configuration[\"A\"]");
        text.ShouldContain("@ConfigurationManager.ConnectionStrings[\"Db\"]");
    }

    [Theory]
    // @@ writes an @: what follows is text.
    [InlineData("<p>ops@@ConfigurationManager.AppSettings[\"A\"]</p>")]
    // The view already names something Configuration.
    [InlineData("@functions { object Configuration = null; }\n<p>@ConfigurationManager.AppSettings[\"A\"]</p>")]
    // Another type's AppSettings.
    [InlineData("<p>@Settings.AppSettings[\"A\"]</p>")]
    public void Leaves_other_views_alone(string view)
    {
        var file = new CodemodFile("Views/A.cshtml", view);

        _codemod.Apply(file).Content.ShouldNotContain("@inject");
    }

    [Fact]
    public void Leaves_files_that_are_not_views_alone()
    {
        var file = new CodemodFile("Controllers/A.cs", "var a = ConfigurationManager.AppSettings[\"A\"];");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
