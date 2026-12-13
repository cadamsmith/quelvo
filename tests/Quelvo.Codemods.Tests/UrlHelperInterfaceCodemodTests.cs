namespace Quelvo.Codemods.Tests;

public class UrlHelperInterfaceCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UrlHelperInterface");
    private readonly UrlHelperInterfaceCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("PermitUrls.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    [InlineData("using System.Web.Mvc;\nclass V { UrlHelper Url { get; } List<UrlHelper> All; object C(object o) => (UrlHelper)o; }\n",
        "using System.Web.Mvc;\nclass V { IUrlHelper Url { get; } List<IUrlHelper> All; object C(object o) => (IUrlHelper)o; }\n")]
    public void Rewrites_type_uses(string code, string expected)
    {
        _codemod.Apply(new CodemodFile("V.cs", code)).Content.ShouldBe(expected);
    }

    [Theory]
    // No MVC import: someone else's UrlHelper.
    [InlineData("namespace N;\nclass T { UrlHelper U; }\n")]
    // A class deriving from it, and a member of that name.
    [InlineData("using Microsoft.AspNetCore.Mvc;\nclass T : UrlHelper { object U(Holder h) => h.UrlHelper; }\n")]
    // Already the interface.
    [InlineData("using Microsoft.AspNetCore.Mvc;\nclass T { IUrlHelper U; }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("T.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
