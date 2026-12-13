namespace Quelvo.Codemods.Tests;

public class NamespacePackagesCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NamespacePackages");

    private readonly NamespacePackagesCodemod _codemod = new();

    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n";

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

    private static ProjectSnapshot Project(string projectText, string code) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["C.cs"] = code });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Orchard.Core.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new ProjectSnapshot("Orchard.Core.csproj", Applied(before, _codemod.Apply(new ProjectSnapshot("Orchard.Core.csproj", before))));

        _codemod.CanApply(once).ShouldBeFalse();
        _codemod.Apply(once).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("namespace App;\nclass C { object Cache => System.Runtime.Caching.MemoryCache.Default; }\n")]
    [InlineData("namespace App;\nclass C { System.Runtime.Caching.ObjectCache? Cache; }\n")]
    [InlineData("using Cache = System.Runtime.Caching.MemoryCache;\nnamespace App;\nclass C { }\n")]
    [InlineData("namespace App\n{\n    using System.Runtime.Caching.Hosting;\n    class C { }\n}\n")]
    public void Adds_the_package_for_any_use(string code)
    {
        var changes = _codemod.Apply(Project(Library, code));

        changes.Files["App.csproj"].ShouldNotBeNull().ShouldContain("<PackageReference Include=\"System.Runtime.Caching\" Version=\"10.0.16\" />");
    }

    [Fact]
    public void Adds_both_directory_services_packages_for_account_management()
    {
        var changes = _codemod.Apply(Project(Library, "using System.DirectoryServices.AccountManagement;\nclass C { PrincipalContext? P; }\n"));

        var project = changes.Files["App.csproj"].ShouldNotBeNull();
        project.ShouldContain("<PackageReference Include=\"System.DirectoryServices.AccountManagement\" Version=\"10.0.16\" />");
        project.ShouldContain("<PackageReference Include=\"System.DirectoryServices\" Version=\"10.0.16\" />");
        project.ShouldNotContain("System.Runtime.Caching");
    }

    [Fact]
    public void Adds_the_msbuild_packages_for_a_build_task()
    {
        var changes = _codemod.Apply(Project(Library,
            "using Microsoft.Build.Framework;\nusing Microsoft.Build.Utilities;\nclass T : Task { [Required] public ITaskItem[] Files { get; set; } public override bool Execute() => true; }\n"));

        var project = changes.Files["App.csproj"].ShouldNotBeNull();
        project.ShouldContain("<PackageReference Include=\"Microsoft.Build.Utilities.Core\" Version=\"18.3.3\" />");
        project.ShouldContain("<PackageReference Include=\"Microsoft.Build.Framework\" Version=\"18.3.3\" />");
    }

    [Fact]
    public void Adds_only_the_protocols_package_for_LDAP_protocols()
    {
        var changes = _codemod.Apply(Project(Library, "using System.DirectoryServices.Protocols;\nclass C { SearchResponse? R; }\n"));

        var project = changes.Files["App.csproj"].ShouldNotBeNull();
        project.ShouldContain("<PackageReference Include=\"System.DirectoryServices.Protocols\" Version=\"10.0.16\" />");
        project.ShouldNotContain("\"System.DirectoryServices\"");
    }

    [Theory]
    [InlineData("namespace App;\n[System.ServiceModel.ServiceContractAttribute] interface I { }\n")]
    [InlineData("using System.ServiceModel.Channels;\nnamespace App;\nclass C { }\n")]
    [InlineData("namespace App;\nclass C { global::System.ServiceModel.EndpointAddress? A; }\n")]
    public void Adds_the_wcf_client_package_for_client_types(string code)
    {
        var changes = _codemod.Apply(Project(Library, code));

        changes.Files["App.csproj"].ShouldNotBeNull().ShouldContain("<PackageReference Include=\"System.ServiceModel.Http\" Version=\"10.1.0\" />");
    }

    [Theory]
    // Syndication is its own package; Web and Activation are server-side WCF, which .NET 10 does not have.
    [InlineData("using System.ServiceModel.Syndication;\nnamespace App;\nclass C { SyndicationFeed? F; }\n")]
    [InlineData("namespace App;\nclass C { object F = new System.ServiceModel.Syndication.SyndicationFeed(); }\n")]
    [InlineData("using System.ServiceModel.Web;\nusing System.ServiceModel.Activation;\nnamespace App;\nclass C { }\n")]
    public void Leaves_namespaces_the_wcf_client_package_does_not_bring_alone(string code)
    {
        var project = Project(Library, code);

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // Only a comment or a string names it.
    [InlineData("namespace App;\n// System.Runtime.Caching was replaced.\nclass C { const string N = \"System.Runtime.Caching\"; }\n")]
    // A namespace that only starts with the same text.
    [InlineData("using System.Runtime.CachingExtras;\nnamespace App;\nclass C { }\n")]
    public void Leaves_code_that_does_not_use_it_alone(string code)
    {
        var project = Project(Library, code);

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"system.runtime.caching\" Version=\"8.0.1\" />\n  </ItemGroup>\n</Project>\n")]
    [InlineData("<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n</Project>\n")]
    public void Leaves_a_project_that_has_the_package_or_is_old_style_alone(string projectText)
    {
        var project = Project(projectText, "using System.Runtime.Caching;\nclass C { }\n");

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
