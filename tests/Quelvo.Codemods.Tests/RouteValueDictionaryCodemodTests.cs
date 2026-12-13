namespace Quelvo.Codemods.Tests;

public class RouteValueDictionaryCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RouteValueDictionary");
    private readonly RouteValueDictionaryCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("PlotRoute.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Drops_the_old_using_when_the_new_one_is_there()
    {
        var file = new CodemodFile("R.cs", "using Microsoft.AspNetCore.Routing;\nusing System.Web.Routing;\nclass R { RouteValueDictionary? V; }\n");

        _codemod.Apply(file).Content.ShouldBe("using Microsoft.AspNetCore.Routing;\nclass R { RouteValueDictionary? V; }\n");
    }

    [Fact]
    public void Adds_the_new_using_next_to_one_kept_for_types_aspnetcore_lacks()
    {
        var once = _codemod.Apply(Fixture("mixed-before.cs"));

        once.Content.ShouldBe(Fixture("mixed-after.cs").Content);
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    [InlineData("using System.Web.Routing;\nclass R { RouteValueDictionary? V; RouteData? D; }\n", "using Microsoft.AspNetCore.Routing;\nclass R { RouteValueDictionary? V; RouteData? D; }\n")]
    [InlineData("using System.Web.Routing;\nclass R { RouteCollection? C; }\n", "using Microsoft.AspNetCore.Routing;\nclass R { RouteCollection? C; }\n")]
    [InlineData("namespace N\n{\n    using System.Web.Routing;\n    class R { RouteData? D; RequestContext? C; }\n}\n", "namespace N\n{\n    using System.Web.Routing;\n    using Microsoft.AspNetCore.Routing;\n    class R { RouteData? D; RequestContext? C; }\n}\n")]
    public void Moves_the_routing_types_aspnetcore_has(string code, string expected)
    {
        _codemod.Apply(new CodemodFile("R.cs", code)).Content.ShouldBe(expected);
    }

    [Theory]
    // Only types ASP.NET Core doesn't have: the using stays, for gone-namespace-usings and the error.
    [InlineData("using System.Web.Routing;\nclass R { RequestContext? C; object T => RouteTable.Routes; }\n")]
    // Nothing from the namespace.
    [InlineData("using System.Web.Routing;\nclass R { }\n")]
    // Already next to the new using.
    [InlineData("using System.Web.Routing;\nusing Microsoft.AspNetCore.Routing;\nclass R { RouteData? D; RequestContext? C; }\n")]
    // Only a comment.
    [InlineData("// System.Web.Routing.RouteValueDictionary was here.\nclass R { }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("R.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
