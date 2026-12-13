namespace Quelvo.Codemods.Tests;

public class ControllerOnExceptionCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ControllerOnException");
    private const string ProjectFile = "Quay.Web.csproj";

    private readonly ControllerOnExceptionCodemod _codemod = new();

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

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Files.Keys.ShouldBe(["BaseController.cs"]);
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("BaseController.cs: line 8: BaseController.OnException now runs from OnActionExecuted");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Drops_override_in_a_sealed_controller()
    {
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["GitController.cs"] = "public sealed class GitController : Controller\n{\n    protected override void OnException(ExceptionContext c)\n    {\n        c.ExceptionHandled = true;\n    }\n}\n",
        }));

        changes.Files["GitController.cs"].ShouldNotBeNull().ShouldContain("public sealed class GitController : Controller, IAsyncResultFilter\n{\n    protected void OnException(ExceptionContext c)");
    }

    [Fact]
    public void Makes_a_controllers_protected_action_hooks_public()
    {
        // NuGet Gallery's AppController: the generated OnActionExecuted in ApiController overrides it.
        const string code = "public abstract class AppController : Controller\n{\n    protected override void OnActionExecuting(ActionExecutingContext c) { }\n    protected override void OnActionExecuted(ActionExecutedContext c) { base.OnActionExecuted(c); }\n}\n";
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["AppController.cs"] = code,
        }));

        changes.Files["AppController.cs"].ShouldBe(code.Replace("protected override", "public override", StringComparison.Ordinal));
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    // A controller that already has OnActionExecuted: left, with a note.
    [InlineData("public class C : Controller\n{\n    protected override void OnException(ExceptionContext c) { }\n    public override void OnActionExecuted(ActionExecutedContext c) { }\n}\n", true)]
    // A HandleErrorAttribute subclass: a filter, not a controller.
    [InlineData("public class Logs : HandleErrorAttribute\n{\n    public override void OnException(ExceptionContext c) { }\n}\n", false)]
    // A Web API controller's, another type.
    [InlineData("public class C : ApiController\n{\n    protected override void OnException(HttpActionExecutedContext c) { }\n}\n", false)]
    public void Leaves_other_overrides_alone(string code, bool noted)
    {
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["C.cs"] = code,
        }));

        changes.Files.ShouldBeEmpty();
        changes.Notes.Count.ShouldBe(noted ? 1 : 0);
    }
}
