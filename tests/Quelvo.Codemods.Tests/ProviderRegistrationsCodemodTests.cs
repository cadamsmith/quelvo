namespace Quelvo.Codemods.Tests;

public class ProviderRegistrationsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ProviderRegistrations");
    private const string ProjectFile = "Quay.Data.Tests.csproj";

    private readonly ProviderRegistrationsCodemod _codemod = new();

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
        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in Folder("after"))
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

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Registers_only_the_ado_net_factories_without_entity_framework()
    {
        var files = Folder("before");
        files[ProjectFile] = files[ProjectFile].Replace("    <PackageReference Include=\"EntityFramework\" Version=\"6.5.2\" />\n", "", StringComparison.Ordinal);

        var text = _codemod.Apply(new ProjectSnapshot(ProjectFile, files)).Files["ProviderRegistrations.cs"].ShouldNotBeNull();

        text.ShouldContain("DbProviderFactories.RegisterFactory(\"System.Data.SQLite\"");
        text.ShouldNotContain("DbConfiguration");
        text.ShouldNotContain("System.Data.Entity");
    }

    [Fact]
    public void Leaves_a_project_with_its_own_type_of_that_name_with_a_note()
    {
        var files = Folder("before");
        files["Setup.cs"] = "namespace Quay.Data.Tests { internal static class ProviderRegistrations { } }\n";

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("its own type named ProviderRegistrations");
    }

    [Theory]
    // Still on .NET Framework; not SDK-style; a config that registers nothing.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net48</TargetFramework>\n  </PropertyGroup>\n</Project>\n", null)]
    [InlineData("<Project ToolsVersion=\"15.0\">\n  <PropertyGroup>\n    <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>\n  </PropertyGroup>\n</Project>\n", null)]
    [InlineData(null, "<configuration>\n  <system.data>\n    <DbProviderFactories>\n      <clear />\n    </DbProviderFactories>\n  </system.data>\n</configuration>\n")]
    public void Leaves_other_projects_alone(string? projectText, string? config)
    {
        var files = Folder("before");
        files[ProjectFile] = projectText ?? files[ProjectFile];
        files["app.config"] = config ?? files["app.config"];

        _codemod.Apply(new ProjectSnapshot(ProjectFile, files)).ShouldBeSameAs(ProjectChanges.None);
    }
}
