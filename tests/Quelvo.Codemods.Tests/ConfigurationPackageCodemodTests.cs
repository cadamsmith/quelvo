namespace Quelvo.Codemods.Tests;

public class ConfigurationPackageCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConfigurationPackage");

    private readonly ConfigurationPackageCodemod _codemod = new();

    private const string Service = """
        using Microsoft.Extensions.Configuration;
        namespace App;
        public class S(IConfiguration configuration) { public string? X => configuration["X"]; }
        """;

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

    private static ProjectSnapshot Project(string projectText, params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = projectText,
        });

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

        changes.Notes.ShouldBeEmpty();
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
    // The Web SDK brings IConfiguration itself.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n")]
    // So does ASP.NET Core's shared framework.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n")]
    // Every configuration package depends on the abstractions.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Microsoft.Extensions.Configuration.Json\" Version=\"10.0.16\" />\n  </ItemGroup>\n</Project>\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"microsoft.extensions.configuration\" Version=\"10.0.16\" />\n  </ItemGroup>\n</Project>\n")]
    // Old-style projects wait for sdk-style-conversion.
    [InlineData("<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n</Project>\n")]
    public void Leaves_a_project_that_already_has_it_alone(string projectText)
    {
        var project = Project(projectText, ("S.cs", Service));

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("namespace App;\npublic class S { }")]
    [InlineData("namespace App;\n// IConfiguration is gone.\npublic class S { const string N = \"IConfiguration\"; }")]
    [InlineData("namespace App;\npublic class S { IConfigurationRoot? Root; }")]
    public void Leaves_a_library_that_does_not_name_it_alone(string code)
    {
        var project = Project("<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n", ("S.cs", code));

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Adds_an_item_group_to_a_project_with_no_packages()
    {
        var changes = _codemod.Apply(Project("<Project Sdk=\"Microsoft.NET.Sdk\">\r\n</Project>\r\n", ("S.cs", Service)));

        changes.Files["App.csproj"].ShouldBe(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Microsoft.Extensions.Configuration.Abstractions\" Version=\"10.0.16\" />\r\n  </ItemGroup>\r\n\r\n</Project>\r\n");
    }
}
