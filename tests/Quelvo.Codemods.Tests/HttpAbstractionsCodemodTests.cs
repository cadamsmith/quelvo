namespace Quelvo.Codemods.Tests;

public class HttpAbstractionsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpAbstractions");
    private readonly HttpAbstractionsCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("VisitorContext.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    // A wrapped expression that needs parentheses keeps them, and a fake context derives from HttpContext.
    [InlineData("using System.Web;\nclass F : HttpContextBase { object W(HttpContext a, HttpContext b) => new HttpContextWrapper(a ?? b).Request; }\n",
        "using System.Web;\nusing Microsoft.AspNetCore.Http;\nclass F : HttpContext { object W(HttpContext a, HttpContext b) => (a ?? b).Request; }\n")]
    // A mock in a test.
    [InlineData("using Moq;\nusing System.Web;\nclass T { Mock<HttpRequestBase> R = new Mock<HttpRequestBase>(); }\n",
        "using Moq;\nusing System.Web;\nusing Microsoft.AspNetCore.Http;\nclass T { Mock<HttpRequest> R = new Mock<HttpRequest>(); }\n")]
    // Written out in full, no using needed.
    [InlineData("class T { System.Web.HttpContextBase C; }\n", "class T { Microsoft.AspNetCore.Http.HttpContext C; }\n")]
    // Already imports ASP.NET Core's namespace.
    [InlineData("using System.Web;\nusing Microsoft.AspNetCore.Http;\nclass T { HttpContextBase C; }\n", "using System.Web;\nusing Microsoft.AspNetCore.Http;\nclass T { HttpContext C; }\n")]
    public void Rewrites_the_shapes_the_apps_use(string code, string expected)
    {
        var once = _codemod.Apply(new CodemodFile("T.cs", code));

        once.Content.ShouldBe(expected);
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // No System.Web import: the name could be anything.
    [InlineData("namespace N;\nclass T { HttpContextBase C; }\n")]
    // A member of that name, not the type.
    [InlineData("using System.Web;\nclass T { object C(Holder h) => h.HttpContextBase; }\n")]
    // System.Web without the types.
    [InlineData("using System.Web;\nclass T { string E(string s) => HttpUtility.HtmlEncode(s); }\n")]
    // Not C#.
    [InlineData("using System.Web; HttpContextBase", "T.txt")]
    public void Leaves_other_code_alone(string code, string path = "T.cs")
    {
        var file = new CodemodFile(path, code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
