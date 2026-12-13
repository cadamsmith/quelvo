namespace Quelvo.Codemods.Tests;

public class SessionStateAttributeCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SessionStateAttribute");
    private readonly SessionStateAttributeCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/TideController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Drops_it_from_a_list_it_shares_only_when_alone_and_keeps_line_endings()
    {
        var file = new CodemodFile("C.cs", "[System.Web.SessionState.SessionState(SessionStateBehavior.Disabled)]\r\npublic class C : Controller { }\r\n");

        _codemod.Apply(file).Content.ShouldBe("public class C : Controller { }\r\n");
    }

    [Theory]
    // Shares its list with another attribute.
    [InlineData("[Authorize, SessionState(SessionStateBehavior.Disabled)]\npublic class C : Controller { }\n")]
    // A behavior read from somewhere else.
    [InlineData("[SessionState(Behaviors.Tide)]\npublic class C : Controller { }\n")]
    // The app's own attribute of that name, with other arguments.
    [InlineData("[SessionState(\"tide\")]\npublic class C : Controller { }\n")]
    public void Leaves_other_attributes_alone(string code)
    {
        var file = new CodemodFile("C.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var file = new CodemodFile("Views/A.cshtml", "@* [SessionState(SessionStateBehavior.Disabled)] *@");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
