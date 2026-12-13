namespace Quelvo.Codemods.Tests;

public class StaticFilesWwwrootCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "StaticFilesWwwroot");

    private const string ProjectFile = "Lantern.Web.csproj";

    private readonly StaticFilesWwwrootCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (from, to) in changes.Moves)
        {
            result.Remove(from, out var moved).ShouldBeTrue(from);
            result[to] = moved!;
        }

        foreach (var (path, text) in changes.Files)
        {
            if (text is null)
            {
                result.Remove(path);
            }
            else
            {
                result[path] = text;
            }
        }

        return result;
    }

    private static string OldProject(string items) => $"""
        <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
          <PropertyGroup>
            <ProjectTypeGuids>{"{349c5851-65df-11da-9384-00065b846f21};{fae04ec0-301f-11d3-bf4b-00c04f79efbc}"}</ProjectTypeGuids>
          </PropertyGroup>
          <ItemGroup>
        {items}
          </ItemGroup>
        </Project>
        """;

    private static ProjectSnapshot Project(string projectText, params string[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText };
        foreach (var file in files)
        {
            all[file] = "x";
        }

        return new ProjectSnapshot("App.csproj", all);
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

        changes.Moves["Scripts/app.js"].ShouldBe("wwwroot/Scripts/app.js"); // the casing on disk, not the project file's
        changes.Notes.ShouldBe([
            "Moved 5 published static file(s) under wwwroot at the same URLs: Content/, favicon.ico, fonts/, Images/, Scripts/. "
            + "wwwroot is copied by dotnet publish, not dotnet build: run the app from its publish folder.",
            "1 file(s) in those folders were never published (not Content items) and stay where they are, unserved as in production; "
            + "delete them if nothing uses them.",
            "Published files IIS served that stay outside wwwroot, so browsers no longer get them: Data/lamps.csv. Move any that browsers "
            + "fetched under wwwroot; keep those the app reads from disk (see the static-files-wwwroot recipe).",
        ]);
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.CanApply(new ProjectSnapshot(ProjectFile, once)).ShouldBeFalse();
        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Leaves_items_with_wildcards_links_or_paths_outside_the_project_and_server_files_alone()
    {
        var project = Project(OldProject("""
                <Content Include="Content\*.css" />
                <Content Include="..\Shared\shared.js"><Link>Scripts\shared.js</Link></Content>
                <Content Include="App_Data\seed.json" />
                <Content Include="Views\Shared\icon.png" />
                <Content Include="Default.aspx" />
                <Content Include="Global.asax" />
                <Content Include="Images\missing.png" />
            """), "Content/a.css", "App_Data/seed.json", "Views/Shared/icon.png", "Default.aspx", "Global.asax");

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Does_not_overwrite_a_file_that_is_already_there()
    {
        var project = Project(OldProject("""    <Content Include="Content\site.css" />"""), "Content/site.css");
        var files = new Dictionary<string, string>(project.Files) { ["wwwroot/Content/site.css"] = "y" };

        _codemod.CanApply(new ProjectSnapshot("App.csproj", files)).ShouldBeFalse();
    }

    [Theory]
    // Not a web application.
    [InlineData("""<Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup><Content Include="Content\site.css" /></ItemGroup></Project>""")]
    // Already SDK-style.
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><Content Include="Content\site.css" /></ItemGroup></Project>""")]
    [InlineData("not xml")]
    public void Leaves_other_projects_alone(string projectText)
    {
        var project = Project(projectText, "Content/site.css");

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Pipeline_reports_the_moves_from_the_input_path()
    {
        var tree = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["Web/App.csproj"] = OldProject("""    <Content Include="Images\logo.png" />"""),
            ["Web/Images/logo.png"] = "",
        };

        var run = CodemodPipeline.Run(tree, [CodemodStep.Of(new StaticFilesWwwrootCodemod())]);

        run.Moves.ShouldBe(new Dictionary<string, string> { ["Web/Images/logo.png"] = "Web/wwwroot/Images/logo.png" });
        run.Tree.Keys.ShouldBe(["Web/App.csproj", "Web/wwwroot/Images/logo.png"]);
        run.Failures.ShouldBeEmpty();
    }
}
