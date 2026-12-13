namespace Quelvo.Codemods.Tests;

public class SystemWebCachingShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SystemWebCachingShim");
    private const string ProjectFile = "Quay.Shared.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n";

    private readonly SystemWebCachingShimCodemod _codemod = new();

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
        after.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Quay.Shared.csproj: System.Web.Caching is now Quay.Shared.SystemWebCaching");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("HttpContext.Current.Cache")]
    [InlineData("System.Web.HttpRuntime.Cache")]
    [InlineData("CurrentHttpContext.Value.Cache")]
    public void The_application_cache_that_is_left_becomes_the_shim(string cache)
    {
        var changes = _codemod.Apply(Project($"public class C {{ public object P() => {cache}.Add(\"k\", 1, null, default, default, default, null); }}\n"));

        changes.Files["Code.cs"].ShouldBe("public class C { public object P() => global::App.SystemWebCaching.Cache.Current.Add(\"k\", 1, null, default, default, default, null); }\n");
        changes.Files.Keys.ShouldContain("SystemWebCaching.cs");
    }

    [Theory]
    // A cache that is an instance (a controller's HttpContext.Cache, ASP.NET Core's IMemoryCache) is not the application cache.
    [InlineData("public class C { public object P(Ctx c) => c.Cache.Get(\"k\"); }\n")]
    [InlineData("using System.Runtime.Caching;\npublic class C { public object P() => MemoryCache.Default.Get(\"k\"); }\n")]
    // Longer names that start with System.Web.Caching's parts.
    [InlineData("public class C { public object P() => System.Web.CachingHelpers.Get(); }\n")]
    public void Leaves_code_that_is_not_System_Web_Caching(string code)
    {
        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_that_has_the_shim()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = Library,
            ["Code.cs"] = "using System.Web.Caching;\npublic class C { public Cache P() => null; }\n",
            ["Shim.cs"] = "namespace App.SystemWebCaching { public sealed class Cache { } }\n",
        };

        _codemod.Apply(new ProjectSnapshot("App.csproj", files)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_projects_that_are_not_SDK_style()
    {
        _codemod.Apply(Project("using System.Web.Caching;\npublic class C { }\n", "<Project ToolsVersion=\"15.0\" />\n")).ShouldBeSameAs(ProjectChanges.None);
    }
}
