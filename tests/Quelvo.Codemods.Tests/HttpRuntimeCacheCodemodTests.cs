namespace Quelvo.Codemods.Tests;

public class HttpRuntimeCacheCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpRuntimeCache");
    private const string ProjectFile = "Quay.Shared.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n";

    private readonly HttpRuntimeCacheCodemod _codemod = new();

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

        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Adds_the_package_in_a_new_item_group_and_the_using_where_the_file_had_none()
    {
        var changes = _codemod.Apply(Project("public class C { public object P() => HttpRuntime.Cache.Get(\"a\"); }\n"));

        changes.Files["App.csproj"].ShouldBe(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n\n  <ItemGroup>\n    <PackageReference Include=\"System.Runtime.Caching\" Version=\"10.0.16\" />\n  </ItemGroup>\n\n</Project>\n");
        changes.Files["Code.cs"].ShouldBe("using System.Runtime.Caching;\n\npublic class C { public object P() => MemoryCache.Default.Get(\"a\"); }\n");
    }

    [Theory]
    // Priorities, callbacks, both expirations, Add, and named arguments have no exact match.
    [InlineData("HttpRuntime.Cache.Insert(\"a\", 1, null, DateTime.UtcNow, Cache.NoSlidingExpiration, CacheItemPriority.High, null);")]
    [InlineData("HttpRuntime.Cache.Insert(\"a\", 1, null, DateTime.UtcNow, TimeSpan.FromMinutes(1));")]
    [InlineData("HttpRuntime.Cache.Add(\"a\", 1, null, DateTime.UtcNow, Cache.NoSlidingExpiration, CacheItemPriority.Normal, null);")]
    [InlineData("HttpRuntime.Cache.Insert(key: \"a\", value: 1);")]
    // Other members, or the cache passed on.
    [InlineData("var n = HttpRuntime.Cache.Count;")]
    [InlineData("Use(HttpRuntime.Cache);")]
    [InlineData("var cache = HttpRuntime.Cache; Use(cache); cache.Remove(\"a\");")]
    // Not the application cache: a controller's HttpContext.Cache, or someone else's Cache.
    [InlineData("HttpContext.Cache.Remove(\"a\");")]
    [InlineData("_store.Cache.Remove(\"a\");")]
    public void Leaves_uses_without_an_exact_match(string statement)
    {
        _codemod.Apply(Project($"public class C {{ public void P() {{ {statement} }} }}\n")).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_files_that_import_the_ASP_NET_Core_memory_cache_and_old_style_projects()
    {
        _codemod.Apply(Project("using Microsoft.Extensions.Caching.Memory;\npublic class C { public object P() => HttpRuntime.Cache.Get(\"a\"); }\n"))
            .Files.ShouldBeEmpty();

        var oldStyle = Project("public class C { public object P() => HttpRuntime.Cache.Get(\"a\"); }\n",
            "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\" />");
        _codemod.CanApply(oldStyle).ShouldBeFalse();
    }
}
