namespace Quelvo.Codemods.Tests;

public class Ef6EdmxProviderCodemodTests
{
    private const string ProjectFile = "Tides.Data.csproj";
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Ef6EdmxProvider");

    private readonly Ef6EdmxProviderCodemod _codemod = new();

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

        changes.Notes.ShouldHaveSingleItem().ShouldContain("regenerating it from the model undoes this");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));
        _codemod.CanApply(new ProjectSnapshot(ProjectFile, once)).ShouldBeFalse();
        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Uses_the_holder_the_project_already_has()
    {
        var files = Folder("before");
        files["Settings/CurrentConfiguration.cs"] = """
            namespace Tides.Data.Settings
            {
                public static class CurrentConfiguration
                {
                    public static void Configure(Microsoft.Extensions.Configuration.IConfiguration value) { }
                }
            }
            """;

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.Keys.ShouldNotContain("CurrentConfiguration.cs");
        changes.Files["TidesModel.Context.cs"]!.ShouldContain(
            "base(global::Tides.Data.Settings.CurrentConfiguration.Value.GetConnectionString(\"TidesEntities\"))");
    }

    [Fact]
    public void Leaves_a_project_that_configures_EF6_itself_with_a_note()
    {
        var files = Folder("before");
        files["TidesConfiguration.cs"] = "using System.Data.Entity;\nnamespace Tides.Data { public class TidesConfiguration : DbConfiguration { } }";

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("configures EF6 in TidesConfiguration.cs");
    }

    [Fact]
    public void Leaves_a_model_without_a_context_in_the_project_with_a_note()
    {
        var files = Folder("before");
        files.Remove("TidesModel.Context.cs");

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("no database-first context");
    }

    [Fact]
    public void Leaves_a_project_with_another_type_named_CurrentConfiguration_with_a_note()
    {
        var files = Folder("before");
        files["CurrentConfiguration.cs"] = "namespace Tides.Data { public class CurrentConfiguration { } }";

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("its own type named CurrentConfiguration");
    }

    [Theory]
    // Another store provider, or no SSDL at all.
    [InlineData("Provider=\"System.Data.SqlClient\"", "Provider=\"Oracle.ManagedDataAccess.Client\"")]
    [InlineData("xmlns=\"http://schemas.microsoft.com/ado/2009/11/edm/ssdl\"", "xmlns=\"urn:other\"")]
    public void Leaves_models_not_on_System_Data_SqlClient_alone(string from, string to)
    {
        var files = Folder("before");
        files["TidesModel.edmx"] = files["TidesModel.edmx"].Replace(from, to, StringComparison.Ordinal);

        _codemod.CanApply(new ProjectSnapshot(ProjectFile, files)).ShouldBeFalse();
    }

    [Fact]
    public void Leaves_a_project_that_is_not_SDK_style_alone()
    {
        var files = Folder("before");
        files[ProjectFile] = "<Project ToolsVersion=\"15.0\" />";

        _codemod.CanApply(new ProjectSnapshot(ProjectFile, files)).ShouldBeFalse();
    }

    [Fact]
    public void The_code_first_codemod_leaves_a_moved_context_without_a_note()
    {
        var before = Folder("before");
        var moved = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        var changes = new Ef6ContextConfigurationCodemod().Apply(new ProjectSnapshot(ProjectFile, moved));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldBeEmpty();
    }
}
