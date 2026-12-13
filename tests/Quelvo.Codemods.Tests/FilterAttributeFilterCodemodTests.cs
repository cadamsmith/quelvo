namespace Quelvo.Codemods.Tests;

public class FilterAttributeFilterCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "FilterAttributeFilter");
    private const string ProjectFile = "Harbour.Portal.Web.csproj";
    private readonly FilterAttributeFilterCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
        files[ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";
        return files;
    }

    private static Dictionary<string, string> Applied(Dictionary<string, string> files, ProjectChanges changes)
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
        var after = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_filter_that_uses_AllowMultiple_with_a_note()
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["A.cs"] = "public class A : FilterAttribute, IActionFilter { public bool Many => AllowMultiple; }\n",
        });

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("A is left as a FilterAttribute");
    }

    [Fact]
    public void Converts_a_filter_whose_AttributeUsage_names_AllowMultiple()
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["A.cs"] = "[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]\npublic class A : FilterAttribute, IAuthorizationFilter { public void OnAuthorization(AuthorizationContext c) { } }\n",
        });

        _codemod.Apply(project).Files["A.cs"].ShouldNotBeNull()
            .ShouldContain("public class A : Attribute, IAuthorizationFilter { public void OnAuthorization(AuthorizationFilterContext c) { } }");
    }

    [Theory]
    // A FilterAttribute without a filter interface, and a filter that isn't a FilterAttribute.
    [InlineData("public class A : FilterAttribute { }\n")]
    [InlineData("public class A : ActionFilterAttribute, IActionFilter { }\n")]
    public void Leaves_other_classes_alone(string code)
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["A.cs"] = code,
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
