namespace Quelvo.Codemods.Tests;

public class ElmahRaiseErrorCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ElmahRaiseError");
    private readonly ElmahRaiseErrorCodemod _codemod = new();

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
    public void Leaves_a_file_that_only_implements_ELMAHs_types_alone()
    {
        var file = new CodemodFile("TableErrorLog.cs", "using Elmah;\npublic class TableErrorLog : ErrorLog { }\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_without_ELMAH_alone()
    {
        var file = new CodemodFile("A.cs", "class A { void M() { Signal.FromCurrentContext().Raise(1); } }\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
