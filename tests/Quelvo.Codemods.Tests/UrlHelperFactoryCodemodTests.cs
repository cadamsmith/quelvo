namespace Quelvo.Codemods.Tests;

public class UrlHelperFactoryCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UrlHelperFactory");

    private readonly UrlHelperFactoryCodemod _codemod = new();

    private static CodemodFile Fixture(string name) => new("Filters/OwnsBed.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    // MVC 5's two-argument form, a request context made in place, a call that could do something each time it is read.
    [InlineData("var u = new UrlHelper(requestContext, routes);")]
    [InlineData("var u = new UrlHelper(new RequestContext(http, data));")]
    [InlineData("var u = new UrlHelper(Make().HttpContext);")]
    // A name the file does not declare as an HttpContext.
    [InlineData("var u = new UrlHelper(requestContext);")]
    public void Leaves_other_arguments_alone(string statement)
    {
        var file = new CodemodFile("Links.cs", $"public class Links\n{{\n    public void Run(object requestContext)\n    {{\n        {statement}\n    }}\n}}\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
