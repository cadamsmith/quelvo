namespace Quelvo.Codemods.Tests;

public class MvcHtmlHelpersCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MvcHtmlHelpers");
    private readonly MvcHtmlHelpersCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Helpers/PlotHtmlHelpers.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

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
    [InlineData("using System.Web;\nclass L { public object Js => System.Web.Mvc.MvcHtmlString.Create(\"x\"); }\n",
        "using System.Web;\nusing Microsoft.AspNetCore.Html;\nclass L { public object Js => new HtmlString(\"x\"); }\n")]
    [InlineData("using System.Web.Mvc;\nclass L { System.Web.Mvc.MvcHtmlString A => MvcHtmlString.Empty; }\n",
        "using System.Web.Mvc;\nusing Microsoft.AspNetCore.Html;\nclass L { HtmlString A => HtmlString.Empty; }\n")]
    public void Rewrites_the_qualified_name_with_or_without_the_using(string before, string after)
    {
        _codemod.Apply(new CodemodFile("L.cs", before)).Content.ShouldBe(after);
    }

    [Theory]
    // A base type, a constructed helper and typeof keep MVC 5's class: they fail to compile where they are.
    [InlineData("using System.Web.Mvc;\nclass PlotHelper : HtmlHelper { }\n")]
    [InlineData("using System.Web.Mvc;\nclass F { object H(ViewContext c, IViewDataContainer d) => new HtmlHelper(c, d); }\n")]
    [InlineData("using System.Web.Mvc;\nclass F { System.Type T => typeof(HtmlHelper); }\n")]
    // A property named HtmlHelper, and a static member ASP.NET Core's HtmlHelper doesn't have.
    [InlineData("using System.Web.Mvc;\nclass F { object HtmlHelper; object V => HtmlHelper.ViewContext; }\n")]
    [InlineData("using System.Web.Mvc;\nclass F { bool V => HtmlHelper.ClientValidationEnabled; }\n")]
    public void Leaves_MVC_5_s_class_where_IHtmlHelper_would_not_do(string code)
    {
        var file = new CodemodFile("F.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Theory]
    // No System.Web.Mvc: not MVC 5's types.
    [InlineData("using Microsoft.AspNetCore.Mvc.Rendering;\nstatic class H { static string V(this HtmlHelper h) => \"\"; }\n")]
    // The app's own type of that name.
    [InlineData("using System.Web.Mvc;\nclass MvcHtmlString { }\nstatic class H { static MvcHtmlString V(this HtmlHelper h) => null; }\n")]
    // Only a comment.
    [InlineData("using System.Web.Mvc;\n// MvcHtmlString and HtmlHelper are gone.\nclass C { }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var file = new CodemodFile("H.cs", code);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_files_that_are_not_csharp_alone()
    {
        var file = new CodemodFile("Views/Home/Index.cshtml", "@using System.Web.Mvc\n@MvcHtmlString.Create(\"x\")");

        _codemod.CanApply(file).ShouldBeFalse();
    }
}
