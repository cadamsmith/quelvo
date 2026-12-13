namespace Quelvo.Codemods.Tests;

public class DependencyResolverCurrentCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DependencyResolverCurrent");
    private const string ProjectFile = "Tidewater.Desk.csproj";

    private readonly DependencyResolverCurrentCodemod _codemod = new();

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

        after["CurrentServices.cs"].ShouldBe(DependencyResolverCurrentCodemod.HolderText("Tidewater.Desk", "\n"));
        after["CurrentServices.cs"].ShouldContain("accessor?.HttpContext?.RequestServices ?? root");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("services-holder-setup adds it");
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // Global.asax.cs is global-asax-program's; without System.Web.Mvc it may be another resolver; a CurrentServices of the app's own.
    [InlineData("Global.asax.cs", "using System.Web.Mvc;\npublic class G { object X() => DependencyResolver.Current.GetService<object>(); }\n")]
    [InlineData("Code.cs", "public class G { object X() => DependencyResolver.Current.GetService<object>(); }\n")]
    public void Leaves_what_is_not_MVCs_resolver(string path, string code)
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            [path] = code,
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Sets_every_holder_up_in_Program_cs()
    {
        var library = new ProjectSnapshot("Lib/Lib.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Lib/Lib.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Lib/CurrentServices.cs"] = DependencyResolverCurrentCodemod.HolderText("Tidewater.Lib", "\n"),
        });
        var program = GlobalAsaxProgramCodemod.Header + " from Global.asax.\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.Run();\n";
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Program.cs"] = program,
            ["CurrentServices.cs"] = DependencyResolverCurrentCodemod.HolderText("Tidewater.Desk", "\n"),
        }) { References = [library] };
        var setup = new ServicesHolderSetupCodemod();

        var changes = setup.Apply(project);

        changes.Files["Program.cs"].ShouldBe(GlobalAsaxProgramCodemod.Header + " from Global.asax.\nvar builder = WebApplication.CreateBuilder(args);\n\n"
            + "// CurrentServices reads the request's services through it (ADR 0229).\nbuilder.Services.AddHttpContextAccessor();\n\n"
            + "var app = builder.Build();\n// Code that used MVC's DependencyResolver.Current reads the app's services through it (ADR 0229).\n"
            + "global::Tidewater.Desk.CurrentServices.Configure(app.Services);\nglobal::Tidewater.Lib.CurrentServices.Configure(app.Services);\n\napp.Run();\n");
        var again = new ProjectSnapshot(ProjectFile, Applied(project.Files, changes)) { References = [library] };
        setup.Apply(again).ShouldBeSameAs(ProjectChanges.None);
    }
}
