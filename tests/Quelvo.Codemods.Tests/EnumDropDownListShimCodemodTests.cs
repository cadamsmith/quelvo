using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class EnumDropDownListShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "EnumDropDownListShim");
    private const string ProjectFile = "Quay.Web.csproj";
    private const string ShimPath = "HtmlHelpers/EnumDropDownListExtensions.cs";

    private readonly EnumDropDownListShimCodemod _codemod = new();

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
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(["Helpers/Fields.cs", ShimPath, "Views/_ViewImports.cshtml"]);
        changes.Files[ShimPath].ShouldNotBeNull().ShouldContain("namespace Quay.Web.HtmlHelpers");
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
    public void Keeps_a_projects_own_overloads_which_take_the_values()
    {
        // NuGet Gallery's shape: its own helper, called with a list of values.
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Helpers/Own.cs"] = "public static class Own\n{\n    public static object EnumDropDownListFor<TModel, TEnum>(this object self, System.Func<TModel, TEnum?> e, System.Collections.Generic.IEnumerable<TEnum> values) where TEnum : struct => null;\n}\n",
            ["Use.cs"] = "public static class Use { public static object Of(object html) => html.EnumDropDownListFor(Choices.All, \"x\"); }\n",
        };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, files)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // A test project, a library off ASP.NET Core.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"xunit.v3\" />\n  </ItemGroup>\n</Project>\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n")]
    public void Leaves_other_projects_alone(string projectText)
    {
        var files = Folder("before");
        files[ProjectFile] = projectText;

        _codemod.Apply(new ProjectSnapshot(ProjectFile, files)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void The_shim_compiles_for_plain_and_nullable_enums()
    {
        var shim = _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))).Files[ShimPath]!;
        const string probe = """
            using Microsoft.AspNetCore.Html;
            using Microsoft.AspNetCore.Mvc.Rendering;
            using Quay.Web.HtmlHelpers;

            public enum Tide { Low, High }

            public class Berth
            {
                public Tide Tide { get; set; }
                public Tide? Next { get; set; }
            }

            public static class Probe
            {
                public static IHtmlContent[] Run(IHtmlHelper<Berth> html) =>
                [
                    html.EnumDropDownListFor(m => m.Tide),
                    html.EnumDropDownListFor(m => m.Next, "Choose"),
                    html.EnumDropDownListFor(m => m.Tide, new { @class = "c" }),
                    html.EnumDropDownListFor(m => m.Next, "Choose", new System.Collections.Generic.Dictionary<string, object>()),
                ];
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Html.HtmlString).Assembly.Location)!, "Microsoft.AspNetCore.*.dll"))
            .Distinct(StringComparer.Ordinal).Select(a => MetadataReference.CreateFromFile(a));
        var compilation = CSharpCompilation.Create("Shim" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(shim, cancellationToken: TestContext.Current.CancellationToken), CSharpSyntaxTree.ParseText(probe, cancellationToken: TestContext.Current.CancellationToken)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        errors.ShouldBeEmpty(string.Join("\n", errors));
    }
}
