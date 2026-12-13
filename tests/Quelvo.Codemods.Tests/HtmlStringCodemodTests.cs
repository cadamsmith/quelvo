namespace Quelvo.Codemods.Tests;

public class HtmlStringCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlString");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";

    private readonly HtmlStringCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        changes.Files.Keys.ShouldBe(["Chrome.cs"]);
        changes.Files["Chrome.cs"].ShouldBe(Folder("after")["Chrome.cs"]);
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new Dictionary<string, string>(before) { ["Chrome.cs"] = _codemod.Apply(new ProjectSnapshot(ProjectFile, before)).Files["Chrome.cs"]! };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // A web project, a library without ASP.NET Core's framework, a project with its own HtmlString type.
    [InlineData("public class C { public IHtmlString P() => null; }\n", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n")]
    [InlineData("public class C { public IHtmlString P() => null; }\n", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    [InlineData("public class HtmlString { }\npublic class C { public IHtmlString P() => null; }\n", Library)]
    // A member that only shares the name.
    [InlineData("public class C { public string P(Page p) => p.HtmlString; }\n", Library)]
    public void Leaves_what_is_not_System_Webs_html_string(string code, string projectText)
    {
        _codemod.Apply(Project(code, projectText)).Files.ShouldBeEmpty();
    }
}
