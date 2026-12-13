namespace Quelvo.Codemods.Tests;

public class HtmlStringWriteToCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlStringWriteTo");
    private readonly HtmlStringWriteToCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Localization/LocalizedText.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Completes_a_class_another_codemod_already_moved_to_IHtmlContent()
    {
        var file = new CodemodFile("T.cs", "using Microsoft.AspNetCore.Html;\nclass T : IHtmlContent\n{\n    public string ToHtmlString() => \"<i></i>\";\n}\n");

        _codemod.Apply(file).Content.ShouldBe(
            "using Microsoft.AspNetCore.Html;\nusing System.IO;\nusing System.Text.Encodings.Web;\nclass T : IHtmlContent\n{\n    public string ToHtmlString() => \"<i></i>\";\n\n    public void WriteTo(TextWriter writer, HtmlEncoder encoder)\n    {\n        writer.Write(ToHtmlString());\n    }\n}\n");
    }

    [Theory]
    // No ToHtmlString to write.
    [InlineData("using System.Web;\nclass T : IHtmlString { public string Value => \"\"; }\n")]
    // ToHtmlString with a parameter is something else.
    [InlineData("using System.Web;\nclass T : IHtmlString { public string ToHtmlString(bool x) => \"\"; }\n")]
    // A class that only calls ToHtmlString.
    [InlineData("using System.Web;\nclass T { string M(IHtmlString h) => h.ToHtmlString(); }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("T.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
