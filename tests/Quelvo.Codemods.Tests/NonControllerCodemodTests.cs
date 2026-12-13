namespace Quelvo.Codemods.Tests;

public class NonControllerCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NonController");

    private readonly NonControllerCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/Plants.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Code(string code) => new("Controllers/Code.cs", code);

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
    public void Uses_the_short_name_when_the_file_already_imports_AspNetCore_Mvc()
    {
        var file = Code("""
            using Microsoft.AspNetCore.Mvc;

            namespace Garden.Web;

            public class Seeds : Controller
            {
            }
            """);

        _codemod.Apply(file).Content.ShouldContain("""
            [NonController]
            public class Seeds : Controller
            """);
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var file = Code("namespace Garden.Web\r\n{\r\n    public class Seeds : System.Web.Mvc.Controller\r\n    {\r\n    }\r\n}\r\n");

        _codemod.Apply(file).Content.ShouldBe(
            "namespace Garden.Web\r\n{\r\n    [Microsoft.AspNetCore.Mvc.NonController]\r\n    public class Seeds : System.Web.Mvc.Controller\r\n    {\r\n    }\r\n}\r\n");
    }

    [Theory]
    // Already routed by both frameworks.
    [InlineData("public class SeedsController : Controller { }")]
    [InlineData("public class SeedsCONTROLLER : Controller { }")]
    // Not routed by either.
    [InlineData("public abstract class Seeds : Controller { }")]
    [InlineData("internal class Seeds : Controller { }")]
    [InlineData("class Seeds : Controller { }")]
    [InlineData("public class Seeds<T> : Controller { }")]
    [InlineData("public class Outer { public class Seeds : Controller { } }")]
    // Not a controller.
    [InlineData("public class Seeds : List<int> { }")]
    [InlineData("public class Seeds : IController { }")]
    [InlineData("public class Seeds { }")]
    // Already decided.
    [InlineData("[NonController] public class Seeds : Controller { }")]
    [InlineData("[Microsoft.AspNetCore.Mvc.NonControllerAttribute] public class Seeds : Controller { }")]
    [InlineData("[Controller] public class Seeds : Controller { }")]
    public void Leaves_other_classes_alone(string code)
    {
        var file = Code(code);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_other_file_types_alone()
    {
        var view = new CodemodFile("Views/Seeds/Index.cshtml", "@{ public class Seeds : Controller { } }");

        _codemod.CanApply(view).ShouldBeFalse();
        _codemod.Apply(view).ShouldBeSameAs(view);
    }
}
