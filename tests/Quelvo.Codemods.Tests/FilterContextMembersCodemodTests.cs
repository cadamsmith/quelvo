namespace Quelvo.Codemods.Tests;

public class FilterContextMembersCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "FilterContextMembers");

    private readonly FilterContextMembersCodemod _codemod = new();

    private static CodemodFile Fixture(string name) => new("Filters/BedFilters.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    // No controller before authorization: ViewBag has nowhere to go.
    [InlineData("public void OnAuthorization(AuthorizationFilterContext c) { c.Controller.ViewBag.X = 1; }")]
    // A temp data write that is not a statement of its own in a block: the save would land outside the if.
    [InlineData("public void OnAuthorization(AuthorizationFilterContext c) { if (c.Result == null) c.Controller.TempData[\"X\"] = 1; }")]
    // Not a filter context.
    [InlineData("public void Run(Wizard c) { c.Controller.ViewBag.X = 1; var p = c.ActionParameters; }")]
    // ActionParameters belongs to the executing context only.
    [InlineData("public void OnActionExecuted(ActionExecutedContext c) { var p = c.ActionParameters; }")]
    public void Leaves_other_code_alone(string member)
    {
        var file = new CodemodFile("Filters/F.cs", $"public class F\n{{\n    {member}\n}}\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
