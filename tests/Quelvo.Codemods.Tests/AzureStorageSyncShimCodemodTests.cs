namespace Quelvo.Codemods.Tests;

public class AzureStorageSyncShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AzureStorageSyncShim");
    private const string ProjectFile = "Harbour.Ledger.csproj";
    private const string StorageProject = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"WindowsAzure.Storage\" Version=\"9.3.3\" />\n  </ItemGroup>\n</Project>\n";
    private readonly AzureStorageSyncShimCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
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

    private static ProjectSnapshot Project(string source, string project = StorageProject) =>
        new(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = project, ["A.cs"] = source });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var after = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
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
    public void Leaves_a_project_with_its_own_AzureStorageSync_with_a_note()
    {
        var changes = _codemod.Apply(Project(
            "using Microsoft.WindowsAzure.Storage.Table;\nclass AzureStorageSync { }\nclass A { void B(CloudTable t) => t.CreateIfNotExists(); }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("AzureStorageSync");
    }

    [Theory]
    // Async calls exist on .NET 10 already.
    [InlineData("using Microsoft.WindowsAzure.Storage.Table;\nclass A { async void B(CloudTable t) => await t.CreateIfNotExistsAsync(); }\n")]
    // A snapshot with every argument, or with none, binds as it is.
    [InlineData("using Microsoft.WindowsAzure.Storage.Blob;\nclass A { async void B(CloudBlockBlob b) => await b.SnapshotAsync(); }\n")]
    // An Execute in a file that doesn't use the storage package.
    [InlineData("class A { void B(Command c) => c.Execute(); }\n")]
    public void Leaves_code_without_the_missing_calls(string code)
    {
        _codemod.Apply(Project(code)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_project_without_the_storage_package()
    {
        var project = Project("using Microsoft.WindowsAzure.Storage.Table;\nclass A { void B(CloudTable t) => t.CreateIfNotExists(); }\n",
            "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");

        _codemod.CanApply(project).ShouldBeFalse();
    }
}
