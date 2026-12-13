namespace Quelvo.Codemods.Tests;

public class ConfigurationStaticAccessorCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConfigurationStaticAccessor");
    private const string ProjectFile = "Orchard.Core.csproj";

    private readonly ConfigurationStaticAccessorCodemod _codemod = new();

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
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldContain("global::Orchard.Core.CurrentConfiguration.Configure(app.Configuration);");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new ProjectSnapshot(ProjectFile, Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before))));

        _codemod.Apply(once).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Configures_the_holder_in_a_generated_Program()
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Program.cs"] = GlobalAsaxProgramCodemod.Header + "\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n",
            ["Paths.cs"] = "using System.Configuration;\nnamespace App { static class Paths { public static string Root => ConfigurationManager.AppSettings[\"Root\"]; } }\n",
        });

        var changes = _codemod.Apply(project);

        changes.Notes.ShouldBeEmpty();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(
            "var app = builder.Build();\n// Static code reads configuration through it (ADR 0165).\nglobal::App.CurrentConfiguration.Configure(app.Configuration);\napp.Run();");
        changes.Files["Paths.cs"].ShouldNotBeNull().ShouldContain("CurrentConfiguration.Value[\"Root\"]");
    }

    [Fact]
    public void Reads_through_the_holder_in_a_class_the_project_creates_with_new()
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Reporter.cs"] = "using System.Configuration;\nnamespace App { public class Reporter { public string Root() => ConfigurationManager.AppSettings[\"Root\"]; } }\n",
            ["Caller.cs"] = "namespace App { class Caller { object R = new Reporter(); } }\n",
        });

        var changes = _codemod.Apply(project);

        changes.Files["Reporter.cs"].ShouldNotBeNull().ShouldContain("public string Root() => CurrentConfiguration.Value[\"Root\"];");
    }

    [Fact]
    public void Adds_a_using_where_the_file_is_outside_the_root_namespace()
    {
        var project = new ProjectSnapshot("Orchard.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Orchard.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Legacy.cs"] = "using System.Configuration;\nnamespace Legacy { static class L { public static string X => ConfigurationManager.AppSettings[\"X\"]; } }\n",
        });

        _codemod.Apply(project).Files["Legacy.cs"].ShouldNotBeNull().ShouldContain("using Orchard.Core;");
    }

    [Fact]
    public void Reads_through_the_holder_in_an_attribute_class()
    {
        var project = new ProjectSnapshot("Orchard.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Orchard.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Gate.cs"] = "using System.Configuration;\nnamespace Orchard.Core { public class GateAttribute : ActionFilterAttribute { public string Key => ConfigurationManager.AppSettings[\"GateKey\"]; } }\n",
        });

        _codemod.Apply(project).Files["Gate.cs"].ShouldNotBeNull().ShouldContain("public string Key => CurrentConfiguration.Value[\"GateKey\"];");
    }

    [Theory]
    // Instance code only.
    [InlineData("using System.Configuration;\nclass C { string X => ConfigurationManager.AppSettings[\"X\"]; }\n")]
    // Other members.
    [InlineData("using System.Web.Configuration;\nstatic class C { static object S => WebConfigurationManager.GetSection(\"x\"); }\n")]
    // Another type with the same shape is not a configuration read.
    [InlineData("static class C { static string X => Settings.AppSettings[\"X\"]; }\n")]
    public void Leaves_other_code_alone(string code)
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["C.cs"] = code,
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_CurrentConfiguration_alone_with_a_note()
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["C.cs"] = "using System.Configuration;\nstatic class C { static string X => ConfigurationManager.AppSettings[\"X\"]; }\n",
            ["CurrentConfiguration.cs"] = "class CurrentConfiguration { }\n",
        });

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("already has a CurrentConfiguration");
    }
}
