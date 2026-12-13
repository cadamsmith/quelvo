namespace Quelvo.Codemods.Tests;

public class AspNetCoreFrameworkReferenceCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AspNetCoreFrameworkReference");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Pipeline = "public class C { public string P(HttpContextBase context) => context.Request.Path; }\n";

    private readonly AspNetCoreFrameworkReferenceCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static ProjectSnapshot Project(string projectText, string code = Pipeline) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

    private static string Library(string tfm = "net10.0", string sdk = "Microsoft.NET.Sdk", string references = "    <Reference Include=\"System.Web\" />\n") =>
        $"<Project Sdk=\"{sdk}\">\n  <PropertyGroup>\n    <TargetFramework>{tfm}</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n{references}  </ItemGroup>\n</Project>\n";

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        changes.Files.Keys.ShouldBe([ProjectFile]);
        changes.Files[ProjectFile].ShouldBe(Folder("after")[ProjectFile]);
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new Dictionary<string, string>(before) { [ProjectFile] = _codemod.Apply(new ProjectSnapshot(ProjectFile, before)).Files[ProjectFile]! };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Adds_the_reference_before_the_project_end_when_there_is_no_item_group()
    {
        var project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n"
                      + "  <Choose><When Condition=\"true\"><ItemGroup><Reference Include=\"System.Web\" /></ItemGroup></When></Choose>\n</Project>\n";

        _codemod.Apply(Project(project)).Files["App.csproj"]!.ShouldContain(
            "</Choose>\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n\n</Project>");
    }

    [Theory]
    // A web project, still on .NET Framework, without System.Web, or already referencing the framework.
    [InlineData("Microsoft.NET.Sdk.Web", "net10.0", "    <Reference Include=\"System.Web\" />\n")]
    [InlineData("Microsoft.NET.Sdk", "net48", "    <Reference Include=\"System.Web\" />\n")]
    [InlineData("Microsoft.NET.Sdk", "net10.0", "    <Reference Include=\"System.Web.Extensions\" />\n")]
    [InlineData("Microsoft.NET.Sdk", "net10.0", "    <Reference Include=\"System.Web\" />\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n")]
    public void Leaves_projects_that_do_not_need_it(string sdk, string tfm, string references)
    {
        _codemod.Apply(Project(Library(tfm, sdk, references))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // HttpUtility is in .NET 10's own System.Web facade; a pipeline type named only in a using or a comment.
    [InlineData("public class C { public string P(string s) => HttpUtility.HtmlEncode(s); }\n")]
    [InlineData("using HttpContext = System.Object;\npublic class C { }\n")]
    [InlineData("// HttpContext.Current is gone\npublic class C { }\n")]
    public void Leaves_libraries_that_name_no_pipeline_type(string code)
    {
        _codemod.Apply(Project(Library(), code)).ShouldBeSameAs(ProjectChanges.None);
    }
}
