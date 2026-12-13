using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class ToHtmlStringShimCodemodTests
{
    private const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n";

    private readonly ToHtmlStringShimCodemod _codemod = new();

    private static ProjectSnapshot Project(string projectText = Web, params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["Quay.Web.csproj"] = projectText };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot("Quay.Web.csproj", all);
    }

    private static readonly (string, string)[] Users =
    [
        ("Views/Beds/Index.cshtml", "@{ var cell = Html.Raw(\"<b>\" + Model.Name + \"</b>\").ToHtmlString(); }\n<td>@cell</td>\n"),
        ("Views/_ViewImports.cshtml", "@using Quay.Web\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n"),
        ("Helpers/Badges.cs", "using Microsoft.AspNetCore.Mvc.Rendering;\n\nnamespace Quay.Web.Helpers\n{\n    public static class Badges\n    {\n        public static string Of(IHtmlHelper html) => html.Raw(\"<i></i>\").ToHtmlString();\n    }\n}\n"),
        ("Helpers/Plain.cs", "namespace Quay.Web.Helpers\n{\n    public static class Plain { }\n}\n"),
    ];

    [Fact]
    public void Gives_the_project_the_extension_and_imports_it_where_it_is_called()
    {
        var changes = _codemod.Apply(Project(files: Users));

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(["Helpers/Badges.cs", "HtmlStrings/ToHtmlStringExtensions.cs", "Views/_ViewImports.cshtml"]);
        changes.Files["Views/_ViewImports.cshtml"].ShouldBe("@using Quay.Web\n@using Quay.Web.HtmlStrings\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n");
        changes.Files["Helpers/Badges.cs"].ShouldNotBeNull().ShouldStartWith("using Microsoft.AspNetCore.Mvc.Rendering;\nusing Quay.Web.HtmlStrings;\n");
        changes.Files["HtmlStrings/ToHtmlStringExtensions.cs"].ShouldNotBeNull().ShouldContain("namespace Quay.Web.HtmlStrings");
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = Project(files: Users);
        var once = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        foreach (var (path, text) in _codemod.Apply(project).Files)
        {
            once[path] = text!;
        }

        _codemod.Apply(new ProjectSnapshot("Quay.Web.csproj", once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_extension_with_a_note()
    {
        var changes = _codemod.Apply(Project(files: [.. Users, ("Helpers/Own.cs", "public static class Own { public static string ToHtmlString(this object o) => \"\"; }\n")]));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("declares its own ToHtmlString extension method");
    }

    [Theory]
    // A test project, a library off ASP.NET Core, a project that never calls it.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"xunit.v3\" />\n  </ItemGroup>\n</Project>\n", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n", true)]
    [InlineData(Web, false)]
    public void Leaves_other_projects_alone(string projectText, bool calls)
    {
        _codemod.Apply(Project(projectText, calls ? Users : [("Helpers/Plain.cs", "public static class Plain { }\n")])).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Returns_the_html_a_helper_and_raw_text_write()
    {
        var shim = _codemod.Apply(Project(files: Users)).Files["HtmlStrings/ToHtmlStringExtensions.cs"]!;
        const string probe = """
            using Microsoft.AspNetCore.Html;
            using Quay.Web.HtmlStrings;

            public static class Probe
            {
                public static string[] Run()
                {
                    var builder = new HtmlContentBuilder();
                    builder.Append("a < b").AppendHtml("<br>");
                    return [new HtmlString("<b>x</b>").ToHtmlString(), builder.ToHtmlString()];
                }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(Microsoft.AspNetCore.Html.HtmlString).Assembly.Location, typeof(Microsoft.AspNetCore.Html.HtmlContentBuilder).Assembly.Location])
            .Distinct(StringComparer.Ordinal).Select(a => MetadataReference.CreateFromFile(a));
        var compilation = CSharpCompilation.Create("Shim" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(shim, cancellationToken: TestContext.Current.CancellationToken), CSharpSyntaxTree.ParseText(probe, cancellationToken: TestContext.Current.CancellationToken)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics));

        var values = (string[])Assembly.Load(stream.ToArray()).GetType("Probe")!.GetMethod("Run")!.Invoke(null, null)!;

        values.ShouldBe(["<b>x</b>", "a &lt; b<br>"]);
    }
}
