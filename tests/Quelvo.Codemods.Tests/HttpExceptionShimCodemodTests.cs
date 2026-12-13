namespace Quelvo.Codemods.Tests;

public class HttpExceptionShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpExceptionShim");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";

    private readonly HttpExceptionShimCodemod _codemod = new();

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

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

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

        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Quay.Portal.csproj: HttpException is now Quay.Portal.HttpException");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_HttpException_with_a_note()
    {
        var changes = _codemod.Apply(Project("public class HttpException : System.Exception { }\npublic class C { void P() => throw new HttpException(); }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("already declares");
    }

    [Fact]
    public void Gives_a_web_project_the_type_too()
    {
        // ADR 0231: Application_Error's `as HttpException` and the 404 its middleware raises.
        var changes = _codemod.Apply(Project("public class C { void P() => throw new HttpException(404, \"x\"); }\n", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));

        changes.Files.Keys.ShouldContain("HttpException.cs");
    }

    [Fact]
    public void Leaves_a_web_project_whose_referenced_library_has_the_type()
    {
        // NuGet Gallery: NuGetGallery.Core gets the type, and a second NuGetGallery.HttpException in the web app would conflict.
        var library = new ProjectSnapshot("Core/Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Core/Core.csproj"] = Library,
            ["Core/Store.cs"] = "public class Store { void P() => throw new HttpException(500, \"x\"); }\n",
        });
        var web = Project("public class C { void P() => throw new HttpException(404, \"x\"); }\n", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n") with { References = [library] };

        _codemod.Apply(web).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // A library without ASP.NET Core's framework, a test project.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n    <PackageReference Include=\"xunit.core\" />\n  </ItemGroup>\n</Project>\n")]
    public void Leaves_projects_that_are_not_libraries_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project("public class C { void P() => throw new HttpException(404, \"x\"); }\n", projectText)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("public class C { string P(Error e) => e.HttpException; }\n")]
    [InlineData("public class C { string P() => \"HttpException\"; }\n")]
    public void Leaves_code_that_does_not_name_the_type(string code)
    {
        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }
}
