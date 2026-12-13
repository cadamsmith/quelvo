using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Configuration;

namespace Quelvo.Codemods.Tests;

public class ConnectionStringSettingsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConnectionStringSettings");
    private const string ProjectFile = "Quay.Web.csproj";
    private const string Type = "global::Quay.Web.ConfiguredConnectionString";

    private readonly ConnectionStringSettingsCodemod _codemod = new();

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

    private static ProjectSnapshot Project(params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />" };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot(ProjectFile, all);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(["ConfiguredConnectionString.cs", "CurrentConfiguration.cs", "Data/BerthStore.cs", "Startup.cs"]);
        changes.Files["ConfiguredConnectionString.cs"].ShouldNotBeNull().ShouldContain("var configuration = global::Quay.Web.CurrentConfiguration.Value;");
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
    public void Keeps_a_member_named_like_the_type()
    {
        // A property named ConnectionStringSettings: its type changes, its name and the reads of it don't.
        const string config = "using System.Configuration;\n\nnamespace Quay.Web\n{\n    public static class Config\n    {\n"
                              + "        public static ConnectionStringSettings ConnectionStringSettings => ConfigurationManager.ConnectionStrings[\"Main\"];\n\n"
                              + "        public static string Provider => ConnectionStringSettings.ProviderName;\n    }\n}\n";

        var changes = _codemod.Apply(Project(("Config.cs", config)));

        changes.Files["Config.cs"].ShouldBe(config
            .Replace("static ConnectionStringSettings ConnectionStringSettings", $"static {Type} ConnectionStringSettings", StringComparison.Ordinal)
            .Replace("ConfigurationManager.ConnectionStrings[\"Main\"]", $"{Type}.Get(\"Main\")", StringComparison.Ordinal));
    }

    [Fact]
    public void Uses_the_class_of_a_referenced_project_that_writes_one()
    {
        // Umbraco's shape: the web project hands the entry to Core's code, which takes the type.
        var core = new ProjectSnapshot("Quay.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Quay.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Database.cs"] = "namespace Quay.Core { public static class Database { public static object Of() => System.Configuration.ConfigurationManager.ConnectionStrings[\"A\"]; } }\n",
        });
        const string use = "using System.Configuration;\n\nnamespace Quay.Web\n{\n    public static class Install\n    {\n        public static void Run(ConnectionStringSettings settings) { }\n    }\n}\n";
        var web = Project(("Install.cs", use)) with { References = [core] };

        var changes = _codemod.Apply(web);

        changes.Files.Keys.ShouldBe(["Install.cs"]);
        changes.Files["Install.cs"].ShouldBe(use.Replace("Run(ConnectionStringSettings", "Run(global::Quay.Core.ConfiguredConnectionString", StringComparison.Ordinal));
        _codemod.Apply(Project(("Install.cs", changes.Files["Install.cs"]!)) with { References = [core] }).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_type_of_that_name_with_a_note()
    {
        var changes = _codemod.Apply(Project(
            ("Own.cs", "namespace Quay.Web.Data { public class ConfiguredConnectionString { } }\n"),
            ("Use.cs", "public static class Use { public static object Of() => System.Configuration.ConfigurationManager.ConnectionStrings[\"A\"]; }\n")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("has its own type named ConfiguredConnectionString");
    }

    [Theory]
    // A project that is not SDK-style yet; a read of an opened Configuration's collection; the collection itself; an entry
    // added to an opened Configuration, which writes the file and takes System.Configuration's type.
    [InlineData("<Project ToolsVersion=\"15.0\" />", "public static class C { public static object Of() => ConfigurationManager.ConnectionStrings[\"A\"]; }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "public static class C { public static object Of(System.Configuration.Configuration c) => c.ConnectionStrings.ConnectionStrings[\"A\"]; }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "public static class C { public static int Of() => ConfigurationManager.ConnectionStrings.Count; }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "public static class C { public static void Of(System.Configuration.Configuration c) => c.ConnectionStrings.ConnectionStrings.Add(new ConnectionStringSettings(\"A\", \"a\", \"p\")); }\n")]
    public void Leaves_other_code_alone(string projectText, string code)
    {
        _codemod.Apply(new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = projectText,
            ["C.cs"] = code,
        })).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Reads_the_entry_and_its_provider_from_configuration_or_null()
    {
        var files = _codemod.Apply(Project(("Use.cs", "public static class Use { public static object Of() => System.Configuration.ConfigurationManager.ConnectionStrings[\"A\"]; }\n"))).Files;
        const string probe = """
            using System.Collections.Generic;
            using Microsoft.Extensions.Configuration;
            using Quay.Web;

            public static class Probe
            {
                public static string[] Run(IConfiguration configuration)
                {
                    CurrentConfiguration.Configure(configuration);
                    var git = ConfiguredConnectionString.Get("git");
                    var plain = ConfiguredConnectionString.Get("Plain");
                    return [git.Name, git.ConnectionString, git.ProviderName, plain.ProviderName, plain.ToString(),
                            ConfiguredConnectionString.Get("Missing") == null ? "null" : "found"];
                }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(IConfiguration).Assembly.Location, typeof(ConfigurationExtensions).Assembly.Location])
            .Distinct(StringComparer.Ordinal).Select(a => MetadataReference.CreateFromFile(a));
        var compilation = CSharpCompilation.Create("Shim" + Guid.NewGuid().ToString("N"),
            [.. new[] { files["ConfiguredConnectionString.cs"]!, files["CurrentConfiguration.cs"]!, probe }
                .Select(t => CSharpSyntaxTree.ParseText(t, cancellationToken: TestContext.Current.CancellationToken))],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Git"] = "Data Source=git.db;BinaryGUID=False",
            ["ConnectionStrings:Plain"] = "Server=.",
            ["ConnectionStringProviders:Git"] = "System.Data.SQLite",
        }).Build();

        var values = (string[])Assembly.Load(stream.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, [configuration])!;

        // Keys read case-insensitively, as web.config's names did; Name is the one asked for.
        values.ShouldBe(["git", "Data Source=git.db;BinaryGUID=False", "System.Data.SQLite", "", "Server=.", "null"]);
    }
}
