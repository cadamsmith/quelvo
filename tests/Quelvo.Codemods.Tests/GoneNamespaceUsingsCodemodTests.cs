namespace Quelvo.Codemods.Tests;

public class GoneNamespaceUsingsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GoneNamespaceUsings");

    private readonly GoneNamespaceUsingsCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/LampsController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Code(string code) => new("Code.cs", code);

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
    [InlineData("using System;\r\nusing System.Web.Routing;\r\n\r\nclass C { }\r\n", "using System;\r\n\r\nclass C { }\r\n")]
    // Roles as a member name does not keep System.Web.Security.
    [InlineData("using System.Web.Security;\nclass C { object P(Info info) => info.Roles; }\n", "class C { object P(Info info) => info.Roles; }\n")]
    [InlineData("namespace N\n{\n    using Autofac.Integration.Mvc;\n\n    class C { }\n}\n", "namespace N\n{\n\n    class C { }\n}\n")]
    [InlineData("using System.Web.Configuration;\nclass C { object P => UserConfiguration.Current; }\n", "class C { object P => UserConfiguration.Current; }\n")]
    [InlineData("using System;\nusing System.Runtime.Remoting.Channels;\nclass C { }\n", "using System;\nclass C { }\n")]
    [InlineData("using System.Web.SessionState;\nclass C { }\n", "class C { }\n")]
    [InlineData("using System.Security.Claims;\nusing System.Web.Helpers;\nclass C { string P => ClaimTypes.Name; }\n", "using System.Security.Claims;\nclass C { string P => ClaimTypes.Name; }\n")]
    public void Drops_the_whole_line(string before, string after)
    {
        _codemod.Apply(Code(before)).Content.ShouldBe(after);
    }

    [Theory]
    // A type of the namespace is still used.
    [InlineData("using System.Runtime.Remoting.Messaging;\nclass C { object P => CallContext.LogicalGetData(\"x\"); }\n")]
    [InlineData("using System.Web.Routing;\nclass C { void P(RouteCollection routes) { } }\n")]
    [InlineData("using System.Runtime.Remoting.Channels;\nclass C { void P() => ChannelServices.RegisterChannel(null, false); }\n")]
    [InlineData("using System.Web.Security;\nclass C { void P() => FormsAuthentication.SignOut(); }\n")]
    [InlineData("using System.Web.Helpers;\nclass C { void P() => AntiForgery.Validate(); }\n")]
    // Aliases, static and global usings, and namespaces that still exist.
    [InlineData("using Hosting = System.Web.Hosting;\nclass C { }\n")]
    [InlineData("global using System.Web.Optimization;\n")]
    [InlineData("using System.Runtime.Remoting;\nclass C { }\n")]
    [InlineData("using System.Web;\nclass C { }\n")]
    [InlineData("using System.Web.Configuration;\nclass C { object P => (CompilationSection)ConfigurationManager.GetSection(\"system.web/compilation\"); }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = Code(code);
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var view = new CodemodFile("Views/_ViewImports.cshtml", "@using System.Web.Optimization\n");

        _codemod.CanApply(view).ShouldBeFalse();
    }
}
