using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class HtmlHelperFactoryCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlHelperFactory");
    private const string ProjectFile = "Quay.Web.Tests.csproj";
    private const string ShimPath = "HtmlHelpers/HtmlHelperFactory.cs";

    private readonly HtmlHelperFactoryCodemod _codemod = new();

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

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe([ShimPath, "Shapes/Panels.cs", "Unit/BadgeHelperTests.cs"]);
        changes.Files[ShimPath].ShouldNotBeNull().ShouldContain("namespace Quay.Web.Tests.HtmlHelpers");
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
    public void Leaves_a_project_with_its_own_file_at_the_factorys_path_with_a_note()
    {
        var files = Folder("before");
        files[ShimPath] = "namespace Quay.Web.Tests.HtmlHelpers { }\n";

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("has its own file HtmlHelpers/HtmlHelperFactory.cs");
    }

    [Theory]
    // Not SDK-style yet; a file still on MVC 5; the generic helper; another class's constructor.
    [InlineData("<Project ToolsVersion=\"15.0\" />", "using Microsoft.AspNetCore.Mvc.Rendering;\nclass C { object H() => new HtmlHelper(new ViewContext(), new ViewPage()); }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "using System.Web.Mvc;\nclass C { object H() => new HtmlHelper(new ViewContext(), new ViewPage()); }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "using Microsoft.AspNetCore.Mvc.Rendering;\nclass C { object H() => new HtmlHelper<int>(new ViewContext(), new ViewPage()); }\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", "using Microsoft.AspNetCore.Mvc.Rendering;\nclass C { object H() => new Other.HtmlHelper(1, 2); }\n")]
    public void Leaves_other_code_alone(string projectText, string code)
    {
        _codemod.Apply(new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = projectText,
            ["C.cs"] = code,
        })).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Builds_a_working_helper_from_an_empty_context_and_from_a_request()
    {
        var shim = _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))).Files[ShimPath]!;
        const string probe = """
            using System.IO;
            using System.Text.Encodings.Web;
            using Microsoft.AspNetCore.Html;
            using Microsoft.AspNetCore.Mvc.Rendering;
            using Microsoft.AspNetCore.Mvc.ViewFeatures;
            using Quay.Web.Tests.HtmlHelpers;

            public static class Probe
            {
                public static string[] Run()
                {
                    // A test's empty context: MVC's own services.
                    var html = HtmlHelperFactory.Create(new ViewContext());
                    // A request's context, here the one the first helper made, with view data of its own.
                    var data = new ViewDataDictionary(html.ViewData) { ["Berth"] = "B7" };
                    var scoped = HtmlHelperFactory.Create(html.ViewContext, data);
                    return [Write(html.TextBox("Berth", "B<7>")), Write(scoped.TextBox("Berth")), html.Encode("<b>")];
                }

                private static string Write(IHtmlContent content)
                {
                    using var writer = new StringWriter();
                    content.WriteTo(writer, HtmlEncoder.Default);
                    return writer.ToString();
                }
            }
            """;
        var framework = Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Html.HtmlString).Assembly.Location)!;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(Directory.EnumerateFiles(framework, "Microsoft.*.dll"))
            .Distinct(StringComparer.Ordinal).Select(a => MetadataReference.CreateFromFile(a));
        var compilation = CSharpCompilation.Create("Shim" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(shim, cancellationToken: TestContext.Current.CancellationToken), CSharpSyntaxTree.ParseText(probe, cancellationToken: TestContext.Current.CancellationToken)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        var values = (string[])Assembly.Load(stream.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, null)!;

        values.ShouldBe([
            "<input id=\"Berth\" name=\"Berth\" type=\"text\" value=\"B&lt;7&gt;\" />",
            "<input id=\"Berth\" name=\"Berth\" type=\"text\" value=\"B7\" />",
            "&lt;b&gt;",
        ]);
    }
}
