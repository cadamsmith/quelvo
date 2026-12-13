namespace Quelvo.Codemods.Tests;

public class DynamicDataNotMigratedCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DynamicDataNotMigrated");
    private const string ProjectFile = "Ledgerline.Web.csproj";
    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n";
    private readonly DynamicDataNotMigratedCodemod _codemod = new();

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

    /// <summary>A web project with a Dynamic Data folder at <c>DynamicData/</c>, plus <paramref name="extra"/>.</summary>
    private static ProjectSnapshot Project(string project = WebProject, params (string Path, string Text)[] extra)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = project,
            ["DynamicData/PageTemplates/List.aspx"] = "<%@ Page %>",
            ["DynamicData/FieldTemplates/Text.ascx"] = "<%@ Control %>",
            ["DynamicData/Setup.cs"] = "namespace Ledgerline.Web.DynamicData { public static class Setup { public static void Register(object r) { } } public class Text { } }\n",
        };
        foreach (var (path, text) in extra)
        {
            files[path] = text;
        }

        return new ProjectSnapshot(ProjectFile, files);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));
        var after = Applied(before, changes);

        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(2);
        changes.Notes[0].ShouldStartWith("Areas/Backoffice/Scaffold: ASP.NET Dynamic Data is not migrated");
        changes.Notes[0].ShouldContain("1 .aspx page and 1 .ascx user control");
        changes.Notes[1].ShouldStartWith("Areas/Backoffice/BackofficeRegistration.cs: line 13: `ScaffoldSetup.Register( routes, \"Backoffice/Data\");` is commented out");
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Notes_other_uses_of_the_folders_types_and_leaves_them()
    {
        const string source = "using Ledgerline.Web.DynamicData;\nclass Admin { object Model = Setup.Model; }\n";
        var changes = _codemod.Apply(Project(extra: ("Admin.cs", source)));

        changes.Files["Admin.cs"].ShouldBe("class Admin { object Model = Setup.Model; }\n");
        changes.Notes.ShouldContain(n => n.StartsWith("Admin.cs: line 2: still uses Setup", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_same_named_member_in_a_file_that_cannot_see_the_type()
    {
        // Text is also a type in the Dynamic Data folder, but this file neither imports its namespace nor is in it.
        const string source = "namespace Ledgerline.Web.Reports { class Report { System.Text.StringBuilder Text = new(); void Write() { Text.Append(\"x\"); } } }\n";
        var changes = _codemod.Apply(Project(extra: ("Reports/Report.cs", source)));

        changes.Files.ShouldNotContainKey("Reports/Report.cs");
        changes.Notes.ShouldNotContain(n => n.StartsWith("Reports/", StringComparison.Ordinal));
    }

    [Theory]
    // A braceless body, an else, and a line shared with other code: a comment would silently change what runs.
    [InlineData("if (on)\n            Setup.Register(r);\n        Next();")]
    [InlineData("if (on) { } else\n            Setup.Register(r);\n        Next();")]
    [InlineData("Setup.Register(r); Next();")]
    [InlineData("foreach (var x in xs) Setup.Register(x);")]
    public void Leaves_a_registration_that_is_not_alone_on_its_lines_in_a_block(string body)
    {
        var source = "using Ledgerline.Web.DynamicData;\nclass Admin\n{\n    void Start(object r, bool on, object[] xs)\n    {\n        " + body + "\n    }\n    void Next() { }\n}\n";
        var changes = _codemod.Apply(Project(extra: ("Admin.cs", source)));

        changes.Files["Admin.cs"].ShouldBe(source.Replace("using Ledgerline.Web.DynamicData;\n", "", StringComparison.Ordinal));
        changes.Notes.Count(n => n.StartsWith("Admin.cs:", StringComparison.Ordinal)).ShouldBe(1);
        changes.Notes.ShouldContain(n => n.Contains("left to fail to compile", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_registration_in_global_asax_to_fail_but_keeps_the_folder_out()
    {
        // Visual Studio's template registers Dynamic Data in Global.asax with the framework's own types, which the
        // folder doesn't declare: no eval app has that shape, so it is left to fail to compile (ADR 0224).
        const string global = "using System.Web.DynamicData;\nclass Global { static MetaModel Model = new MetaModel(); void Application_Start() { Model.RegisterContext(typeof(object)); } }\n";
        var changes = _codemod.Apply(Project(extra: ("Global.asax.cs", global)));

        changes.Files.ShouldContainKey(ProjectFile);
        changes.Files.ShouldNotContainKey("Global.asax.cs");
    }

    [Theory]
    // Only page templates, only field templates, and templates in the wrong subfolder.
    [InlineData("DynamicData/PageTemplates/List.aspx", "DynamicData/Content/Text.ascx")]
    [InlineData("DynamicData/Templates/List.aspx", "DynamicData/FieldTemplates/Text.ascx")]
    [InlineData("Admin/PageTemplates/List.aspx", "Other/FieldTemplates/Text.ascx")]
    public void Leaves_projects_without_a_dynamic_data_folder(string page, string field)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = WebProject, [page] = "", [field] = "" };

        _codemod.CanApply(new ProjectSnapshot(ProjectFile, files)).ShouldBeFalse();
    }

    [Fact]
    public void Leaves_a_project_that_is_not_sdk_style()
    {
        _codemod.CanApply(Project("<Project ToolsVersion=\"15.0\">\n</Project>\n")).ShouldBeFalse();
    }
}
