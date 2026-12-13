namespace Quelvo.Codemods.Tests;

public class MvcCheckBoxListShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MvcCheckBoxListShim");
    private const string ProjectFile = "Quay.Web.csproj";
    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";
    private const string View = "@using MvcCheckBoxList.Model\n@Html.CheckBoxListFor(m => m.Picked, m => m.All, i => i.Id, i => i.Name, m => m.Chosen, Position.Vertical)\n";
    private readonly MvcCheckBoxListShimCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(Dictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(string view, string project = WebProject, string? source = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = project, ["Views/Crew/Edit.cshtml"] = view };
        if (source is not null)
        {
            files["Helpers.cs"] = source;
        }

        return new ProjectSnapshot(ProjectFile, files);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var after = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBe(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_helper_with_a_note()
    {
        var changes = _codemod.Apply(Project(View, source: "class MvcCheckBoxListExtensions { }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("MvcCheckBoxListExtensions");
    }

    [Fact]
    public void Leaves_views_without_the_package()
    {
        _codemod.CanApply(Project("@Html.CheckBoxFor(m => m.Active)\n")).ShouldBeFalse();
    }

    [Fact]
    public void Leaves_a_project_that_is_not_a_web_project()
    {
        _codemod.CanApply(Project(View, "<Project Sdk=\"Microsoft.NET.Sdk\" />\n")).ShouldBeFalse();
    }
}
