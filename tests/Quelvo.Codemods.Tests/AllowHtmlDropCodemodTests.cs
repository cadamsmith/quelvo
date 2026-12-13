namespace Quelvo.Codemods.Tests;

public class AllowHtmlDropCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AllowHtmlDrop");
    private readonly AllowHtmlDropCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Models/BulletinModel.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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

    [Fact]
    public void Keeps_line_endings()
    {
        var file = new CodemodFile("M.cs", "class M\r\n{\r\n    [AllowHtml]\r\n    public string Body { get; set; }\r\n}\r\n");

        _codemod.Apply(file).Content.ShouldBe("class M\r\n{\r\n    public string Body { get; set; }\r\n}\r\n");
    }

    [Fact]
    public void Drops_ValidateInput_false_and_leaves_ValidateInput_true()
    {
        var file = new CodemodFile("C.cs", "class C\n{\n    [HttpPost, ValidateInput(false)]\n    public void Save() { }\n\n    [System.Web.Mvc.ValidateInput(false)]\n    public void Post() { }\n\n    [ValidateInput(true)]\n    public void Get() { }\n}\n");

        _codemod.Apply(file).Content.ShouldBe("class C\n{\n    [HttpPost]\n    public void Save() { }\n\n    public void Post() { }\n\n    [ValidateInput(true)]\n    public void Get() { }\n}\n");
    }

    [Theory]
    // The app's own attribute of that name.
    [InlineData("class AllowHtmlAttribute : System.Attribute { }\nclass M { [AllowHtml] public string Body { get; set; } }\n")]
    // An attribute with arguments is not MVC's.
    [InlineData("class M { [AllowHtml(true)] public string Body { get; set; } }\n")]
    // Only a comment or a string.
    [InlineData("class M { // [AllowHtml]\n public string Body { get; set; } = \"AllowHtml\"; }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("M.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var file = new CodemodFile("Views/Home/Index.cshtml", "@* [AllowHtml] *@");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
