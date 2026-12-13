using System.Text.RegularExpressions;

namespace Quelvo.Codemods.Tests;

public class ChildActionViewComponentCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChildActionViewComponent");
    private const string ProjectFile = "Harbor.Berths.csproj";

    private readonly ChildActionViewComponentCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(string action, params (string Path, string Content)[] extra)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n",
            ["Controllers/HomeController.cs"] = "using Microsoft.AspNetCore.Mvc;\nnamespace App.Controllers\n{\n    public class HomeController : Controller\n    {\n        private readonly Db db = new Db();\n        private int count;\n\n"
                                              + action + "\n    }\n}\n",
            ["Views/Shared/_Nav.cshtml"] = "<nav></nav>\n",
            ["Views/Shared/_Layout.cshtml"] = "@Html.Action(\"Nav\", \"Home\")\n",
        };
        foreach (var (path, content) in extra)
        {
            files[path] = content;
        }

        return new ProjectSnapshot("App.csproj", files);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Controllers/DockController.cs: child action DockController.Weather is left: it has other attributes (a view component takes none of them).");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        var again = _codemod.Apply(new ProjectSnapshot(ProjectFile, once));
        again.Files.ShouldBeEmpty();
        again.Notes.ShouldHaveSingleItem().ShouldContain("DockController.Weather is left");
    }

    [Fact]
    public void Names_the_class_the_call_and_the_view_the_same_way()
    {
        // The build checks none of these: a wrong name or path fails only when the page renders.
        var changes = _codemod.Apply(Project("        [ChildActionOnly]\n        public PartialViewResult Nav()\n        {\n            return PartialView(\"_Nav\");\n        }"));

        changes.Notes.ShouldBeEmpty();
        var component = changes.Files["ViewComponents/NavViewComponent.cs"]!;
        component.ShouldContain("public class NavViewComponent : ViewComponent");
        component.ShouldContain("return View(\"~/Views/Shared/_Nav.cshtml\");");
        changes.Files["Views/Shared/_Layout.cshtml"].ShouldBe("@await Component.InvokeAsync(\"Nav\")\n");
        changes.Files["Controllers/HomeController.cs"]!.ShouldNotContain("Nav");
    }

    [Fact]
    public void Finds_the_view_in_the_controller_folder_first()
    {
        var changes = _codemod.Apply(Project(
            "        [ChildActionOnly]\n        public PartialViewResult Nav()\n        {\n            return PartialView(\"_Nav\", 3);\n        }",
            ("Views/Home/_Nav.cshtml", "<nav></nav>\n")));

        changes.Files["ViewComponents/NavViewComponent.cs"]!.ShouldContain("return View(\"~/Views/Home/_Nav.cshtml\", 3);");
        changes.Files["ViewComponents/NavViewComponent.cs"]!.ShouldNotContain("var db");
    }

    [Theory]
    [InlineData("[ChildActionOnly, OutputCache(Duration = 60)] public PartialViewResult Nav() { return PartialView(\"_Nav\"); }", "other attributes")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav(int id) { return PartialView(\"_Nav\"); }", "takes parameters")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() => PartialView(\"_Nav\");", "block body")]
    // One argument may be a view name or a model: the syntax does not say which.
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() { var n = Name(); return PartialView(n); }", "returns something other")]
    [InlineData("[ChildActionOnly] public ActionResult Nav() { if (count > 0) { return Content(\"x\"); } return PartialView(\"_Nav\"); }", "returns something other")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() { ViewBag.Count = count; return PartialView(\"_Nav\"); }", "the controller's count")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() { ViewBag.Id = Session[\"id\"]; return PartialView(\"_Nav\"); }", "uses Session")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() { ViewBag.Db = this.db; return PartialView(\"_Nav\"); }", "this or base")]
    [InlineData("[ChildActionOnly] public PartialViewResult Nav() { return PartialView(\"_Missing\"); }", "is not in Views/Home or Views/Shared")]
    public void Leaves_child_actions_it_cannot_move_with_a_note(string action, string reason)
    {
        var changes = _codemod.Apply(Project("        " + action));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Theory]
    // A base type other than Controller, whose members a syntax check cannot see.
    [InlineData("AppController")]
    public void Leaves_controllers_with_another_base_type(string baseType)
    {
        var project = Project("        [ChildActionOnly]\n        public PartialViewResult Nav() { return PartialView(\"_Nav\"); }");
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        files["Controllers/HomeController.cs"] = files["Controllers/HomeController.cs"].Replace(": Controller", ": " + baseType, StringComparison.Ordinal);

        var changes = _codemod.Apply(new ProjectSnapshot("App.csproj", files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("base type is not Controller");
    }

    [Fact]
    public void Leaves_a_name_taken_by_another_type_with_a_note()
    {
        var changes = _codemod.Apply(Project(
            "        [ChildActionOnly]\n        public PartialViewResult Nav() { return PartialView(\"_Nav\"); }",
            ("Components/NavViewComponent.cs", "public class NavViewComponent { }\n")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("NavViewComponent is taken");
    }

    [Fact]
    public void Notes_calls_to_a_moved_action_it_does_not_rewrite()
    {
        var changes = _codemod.Apply(Project(
            "        [ChildActionOnly]\n        public PartialViewResult Nav() { return PartialView(\"_Nav\"); }",
            ("Views/Home/Index.cshtml", "@{ Html.RenderAction(\"Nav\"); }\n")));

        changes.Files.ShouldContainKey("ViewComponents/NavViewComponent.cs");
        changes.Files.ShouldNotContainKey("Views/Home/Index.cshtml");
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Views/Home/Index.cshtml: Html.RenderAction(\"Nav\"...) is left");
    }

    [Fact]
    public void Leaves_projects_without_child_actions_alone()
    {
        _codemod.Apply(Project("        public ActionResult Index() { return View(); }")).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_the_regions_around_a_moved_action_in_the_controller()
    {
        var project = Project("        #region Child actions\n\n        [ChildActionOnly]\n        public ActionResult Nav()\n        {\n            return PartialView(\"_Nav\");\n        }\n\n        #endregion\n");

        var changes = _codemod.Apply(project);

        var controller = changes.Files["Controllers/HomeController.cs"].ShouldNotBeNull();
        Regex.Matches(controller, @"#region\b").Count.ShouldBe(1);
        Regex.Matches(controller, @"#endregion\b").Count.ShouldBe(1);
        controller.ShouldNotContain("ChildActionOnly");
        foreach (var (path, text) in changes.Files.Where(f => f.Key.Contains("ViewComponent", StringComparison.Ordinal)))
        {
            text.ShouldNotBeNull().ShouldNotContain("#region", customMessage: path);
            text.ShouldNotContain("#endregion", customMessage: path);
        }
    }
}
