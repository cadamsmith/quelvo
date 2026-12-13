using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class TestConfigurationCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "TestConfiguration");
    private const string ProjectFile = "Quay.Web.Tests.csproj";

    private readonly TestConfigurationCodemod _codemod = new();

    /// <summary>The holder configuration-static-accessor writes into a project whose static code reads a setting.</summary>
    private static readonly string Holder = new ConfigurationStaticAccessorCodemod().Apply(new ProjectSnapshot("Quay.Web.csproj",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Quay.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Limits.cs"] = "using System.Configuration;\nnamespace Quay.Web { public static class Limits { public static string Of() => ConfigurationManager.AppSettings[\"Berths:Limit\"]; } }\n",
        })).Files["CurrentConfiguration.cs"]!;

    /// <summary>The web project the tests reference, with that holder.</summary>
    private static readonly ProjectSnapshot Web = new("Quay.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Quay.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
        ["CurrentConfiguration.cs"] = Holder,
    });

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static ProjectSnapshot Tests(Dictionary<string, string> files) => new ProjectSnapshot(ProjectFile, files) { References = [Web] };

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
        var changes = _codemod.Apply(Tests(before));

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
        var once = Applied(before, _codemod.Apply(Tests(before)));

        _codemod.Apply(Tests(once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Sets_up_the_test_projects_own_holder_and_a_services_holder_with_mvcs_default_resolver()
    {
        var files = Folder("before");
        files["CurrentConfiguration.cs"] = Holder.Replace("namespace Quay.Web", "namespace Quay.Web.Tests", StringComparison.Ordinal);
        var web = Web with
        {
            Files = new Dictionary<string, string>(Web.Files, StringComparer.Ordinal)
            {
                ["CurrentServices.cs"] = "namespace Quay.Web\n{\n    /// <summary>Was MVC's DependencyResolver.Current (ADR 0229).</summary>\n    public static class CurrentServices\n    {\n        public static void Configure(System.IServiceProvider services) { }\n    }\n}\n",
            },
        };

        var text = _codemod.Apply(new ProjectSnapshot(ProjectFile, files) { References = [web] }).Files["TestConfiguration.cs"].ShouldNotBeNull();

        text.ShouldContain("            global::Quay.Web.CurrentConfiguration.Configure(configuration);\n            global::Quay.Web.Tests.CurrentConfiguration.Configure(configuration);\n");
        text.ShouldContain("            global::Quay.Web.CurrentServices.Configure(new DefaultResolver());\n");
        text.ShouldContain("if (serviceType.IsInterface || serviceType.IsAbstract)");
    }

    [Theory]
    // Not a test project; a reference without a holder; a test project that configures it itself.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", false, "")]
    [InlineData(null, true, "")]
    [InlineData(null, false, "class Setup { void S() => global::Quay.Web.CurrentConfiguration.Configure(null); }\n")]
    public void Leaves_other_projects_alone(string? projectText, bool noHolder, string own)
    {
        var files = Folder("before");
        files[ProjectFile] = projectText ?? files[ProjectFile];
        files["Setup.cs"] = own;
        var web = noHolder ? new ProjectSnapshot("Quay.Web.csproj", new Dictionary<string, string> { ["Quay.Web.csproj"] = "<Project />" }) : Web;

        _codemod.Apply(new ProjectSnapshot(ProjectFile, files) { References = [web] }).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Configures_the_holder_before_any_test_so_reads_return_the_settings_or_null()
    {
        var setup = _codemod.Apply(Tests(Folder("before"))).Files["TestConfiguration.cs"]!;
        const string probe = """
            public static class Probe
            {
                public static string[] Run() =>
                [
                    Quay.Web.CurrentConfiguration.Value["Berths:Limit"] ?? "null",
                    Quay.Web.CurrentConfiguration.Value["Missing"] ?? "null",
                ];
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(typeof(Microsoft.Extensions.Configuration.ConfigurationBuilder).Assembly.Location)!, "Microsoft.Extensions.*.dll"))
            .Distinct(StringComparer.Ordinal).Select(a => MetadataReference.CreateFromFile(a));
        var compilation = CSharpCompilation.Create("Tests" + Guid.NewGuid().ToString("N"),
            [.. new[] { Holder, setup, probe }
                .Select(t => CSharpSyntaxTree.ParseText(t, cancellationToken: TestContext.Current.CancellationToken))],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        File.Exists(settings).ShouldBeFalse("the test host has its own appsettings.json");

        var values = (string[])Assembly.Load(stream.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, null)!;

        // No appsettings.json in this output: every read is null, as from an App.config without settings.
        values.ShouldBe(["null", "null"]);
    }
}
