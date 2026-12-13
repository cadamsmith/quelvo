namespace Quelvo.Codemods.Tests;

public class WcfClientConfigConstructorsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "WcfClientConfigConstructors");
    private readonly WcfClientConfigConstructorsCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Service References/ShelfService/Reference.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    public void Keeps_line_endings_and_the_comments_of_members_it_keeps()
    {
        var file = new CodemodFile("C.cs",
            "class C : ClientBase<I>\r\n{\r\n    /// <summary>Config.</summary>\r\n    public C(string name) : base(name) { }\r\n\r\n"
            + "    /// <summary>Code.</summary>\r\n    public C(Binding b, EndpointAddress a) : base(b, a) { }\r\n}\r\n");

        _codemod.Apply(file).Content.ShouldBe(
            "class C : ClientBase<I>\r\n{\r\n    /// <summary>Code.</summary>\r\n    public C(Binding b, EndpointAddress a) : base(b, a) { }\r\n}\r\n");
    }

    [Fact]
    public void Keeps_a_region_before_a_removed_constructor()
    {
        var file = new CodemodFile("C.cs",
            "class C : global::System.ServiceModel.ClientBase<I>\n{\n    #region Constructors\n    public C(string name) : base(name) { }\n    #endregion\n}\n");

        _codemod.Apply(file).Content.ShouldBe(
            "class C : global::System.ServiceModel.ClientBase<I>\n{\n    #region Constructors\n    #endregion\n}\n");
    }

    [Theory]
    // Not a WCF client proxy.
    [InlineData("class C : Base { public C() { } public C(string name) : base(name) { } }\n")]
    // A string that is not passed on as the configuration name.
    [InlineData("class C : ClientBase<I> { public C(string url) : base(new BasicHttpBinding(), new EndpointAddress(url)) { } }\n")]
    // A parameterless constructor that does something, or that chains.
    [InlineData("class C : ClientBase<I> { public C() { Endpoint.Name = \"x\"; } }\n")]
    [InlineData("class C : ClientBase<I> { public C() : base(Defaults.Binding, Defaults.Address) { } }\n")]
    // A static constructor.
    [InlineData("class C : ClientBase<I> { static C() { } }\n")]
    // ClientBase named in a comment only.
    [InlineData("// ClientBase<I> was here\nclass C { public C() { } }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("C.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var file = new CodemodFile("Web.config", "<client><endpoint contract=\"ClientBase\" /></client>");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
