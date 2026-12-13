namespace Quelvo.Codemods.Tests;

public class RequestContextHttpContextCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RequestContextHttpContext");
    private readonly RequestContextHttpContextCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Lanterns.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Resolves_a_name_in_its_own_scope()
    {
        var code = "using System.Web.Routing;\nclass T {\n"
            + "    object A(RequestContext context) => context.HttpContext;\n"
            + "    object B(Other context) => context.HttpContext;\n}\n";

        _codemod.Apply(new CodemodFile("T.cs", code)).Content.ShouldBe(
            "using System.Web.Routing;\nusing Microsoft.AspNetCore.Http;\nclass T {\n"
            + "    object A(HttpContext context) => context;\n"
            + "    object B(Other context) => context.HttpContext;\n}\n");
    }

    [Fact]
    public void Writes_out_a_qualified_type_in_full()
    {
        _codemod.Apply(new CodemodFile("T.cs", "class T { void A(System.Web.Routing.RequestContext rc) { var p = rc.HttpContext.Request; } }\n")).Content
            .ShouldBe("class T { void A(Microsoft.AspNetCore.Http.HttpContext rc) { var p = rc.Request; } }\n");
    }

    [Theory]
    // Web API's RequestContext is another type.
    [InlineData("using System.Web.Http.Controllers;\nusing System.Web.Mvc;\nclass T { object P(HttpActionContext actionContext) => actionContext.RequestContext.Principal; }\n")]
    // No System.Web or MVC import: someone else's RequestContext.
    [InlineData("namespace N;\nclass T { RequestContext C; object H(Holder holderContext) => holderContext.RequestContext; }\n")]
    // A receiver that isn't a context, request or URL helper, and this.
    [InlineData("using System.Web.Mvc;\nclass T { object H(MvcHandler handler) => handler.RequestContext; object S() => this.RequestContext; }\n")]
    // A class deriving from it.
    [InlineData("using System.Web.Routing;\nclass T : RequestContext { }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("T.cs", code);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
