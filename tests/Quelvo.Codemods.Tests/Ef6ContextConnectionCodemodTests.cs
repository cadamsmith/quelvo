namespace Quelvo.Codemods.Tests;

public class Ef6ContextConnectionCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Ef6ContextConnection");

    private readonly Ef6ContextConnectionCodemod _codemod = new();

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

    private const string CodePath = "Data/Code.cs";

    private static ProjectSnapshot Project(string code, string? provider = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            [CodePath] = code,
        };
        if (provider is not null)
        {
            files["appsettings.json"] = $"{{ \"ConnectionStringProviders\": {{ \"App\": \"{provider}\" }} }}";
        }

        return new ProjectSnapshot("App.csproj", files);
    }

    private static string Context(string modifiers = "public", string argument = "\"name=App\"") =>
        $"using System.Data.Entity;\n\nnamespace App\n{{\n    {modifiers} class AppContext : DbContext\n    {{\n"
        + $"        public AppContext()\n            : base({argument})\n        {{\n        }}\n    }}\n}}\n";

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Harbour.Ledger.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Files.Keys.Order().ShouldBe(["Data/ArchiveContext.cs", "Data/LedgerContext.cs"]);
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Harbour.Ledger.csproj", before)));

        _codemod.Apply(new ProjectSnapshot("Harbour.Ledger.csproj", once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("System.Data.SQLite")]
    [InlineData("MySql.Data.MySqlClient")]
    public void Moves_a_context_on_another_provider(string provider)
    {
        var rewritten = _codemod.Apply(Project(Context(), provider)).Files[CodePath]!;

        rewritten.ShouldContain(": base(ConfiguredConnection(\"App\"), true)");
        rewritten.ShouldContain("private static DbConnection ConfiguredConnection(string name)");
    }

    [Fact]
    public void Moves_a_partial_context_whatever_its_provider()
    {
        _codemod.Apply(Project(Context("public partial"))).Files[CodePath]!.ShouldContain(": base(ConfiguredConnection(\"App\"), true)");
    }

    [Fact]
    public void Ef6_context_configuration_leaves_a_context_it_moved()
    {
        var project = Project(Context(), "System.Data.SQLite");
        var moved = Applied(project.Files, _codemod.Apply(project));

        new Ef6ContextConfigurationCodemod().Apply(new ProjectSnapshot("App.csproj", moved)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Connection_string_settings_reads_the_entry_from_configuration_after_it()
    {
        var project = Project(Context(), "System.Data.SQLite");
        var moved = Applied(project.Files, _codemod.Apply(project));

        var read = new ConnectionStringSettingsCodemod().Apply(new ProjectSnapshot("App.csproj", moved)).Files[CodePath]!;

        read.ShouldContain("var entry = global::App.ConfiguredConnectionString.Get(name)");
    }

    [Theory]
    // SQL Server, or no provider: ef6-context-configuration's.
    [InlineData("public", "\"name=App\"", "System.Data.SqlClient")]
    [InlineData("public", "\"name=App\"", "Microsoft.Data.SqlClient")]
    [InlineData("public", "\"name=App\"", null)]
    // Not name=: a database name or a whole connection string.
    [InlineData("public partial", "\"App\"", null)]
    [InlineData("public partial", "\"Data Source=app.db\"", null)]
    [InlineData("public partial", "connectionString", null)]
    // Abstract or static.
    [InlineData("public abstract partial", "\"name=App\"", "System.Data.SQLite")]
    public void Leaves_other_contexts_alone(string modifiers, string argument, string? provider)
    {
        _codemod.Apply(Project(Context(modifiers, argument), provider)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_context_that_already_has_a_member_of_the_helper_s_name()
    {
        var code = Context("public partial").Replace("        public AppContext()", "        private static int ConfiguredConnection;\n\n        public AppContext()", StringComparison.Ordinal);

        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_context_that_others_derive_from()
    {
        var code = Context("public partial") + "namespace App { public class Derived : AppContext { } }\n";

        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_that_is_not_SDK_style_or_has_no_context()
    {
        var project = Project(Context("public partial"));
        _codemod.Apply(new ProjectSnapshot("App.csproj", new Dictionary<string, string>(project.Files) { ["App.csproj"] = "<Project ToolsVersion=\"15.0\" />" }))
            .ShouldBeSameAs(ProjectChanges.None);
        _codemod.Apply(Project("public class C { }\n")).ShouldBeSameAs(ProjectChanges.None);
    }
}
