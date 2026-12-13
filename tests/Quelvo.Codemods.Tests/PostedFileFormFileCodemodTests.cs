namespace Quelvo.Codemods.Tests;

public class PostedFileFormFileCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "PostedFileFormFile");
    private readonly PostedFileFormFileCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/ManifestController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Renames_the_type_in_a_cast_and_a_validator_without_member_reads()
    {
        var file = new CodemodFile("A.cs", "using System.Web;\nclass A { bool Ok(object value) { var f = value as HttpPostedFileBase; return f != null && f.FileName != \"\"; } }\n");

        _codemod.Apply(file).Content.ShouldBe(
            "using System.Web;\nusing Microsoft.AspNetCore.Http;\nclass A { bool Ok(object value) { var f = value as IFormFile; return f != null && f.FileName != \"\"; } }\n");
    }

    [Theory]
    // A test double: a person decides what it becomes.
    [InlineData("class StubFile : HttpPostedFileBase { }\n")]
    [InlineData("class T { void M() { var f = new Mock<HttpPostedFileBase>(); f.Setup(x => x.InputStream); } }\n")]
    // Only a comment or a string names it.
    [InlineData("class T { // HttpPostedFileBase\n string N = \"HttpPostedFileBase\"; }\n")]
    // Another namespace's type of that name.
    [InlineData("class T { void M(Uploads.HttpPostedFileBase f) { } }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("T.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var file = new CodemodFile("Views/A.cshtml", "@model HttpPostedFileBase");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
