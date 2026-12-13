namespace Quelvo.Codemods.Tests;

public class HtmlTextWriterShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HtmlTextWriterShim");
    private const string ProjectFile = "Tidewater.Widgets.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n";
    private readonly HtmlTextWriterShimCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files.ToDictionary(), StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(string projectFile, string projectText, params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { [projectFile] = projectText };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot(projectFile, all);
    }

    private static string References(params string[] projects) =>
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n"
        + string.Concat(projects.Select(p => $"    <ProjectReference Include=\"..\\{p}\\{p}.csproj\" />\n"))
        + "  </ItemGroup>\n</Project>\n";

    private const string Extension =
        "using System.Web.UI;\nnamespace Tidewater.Core { public static class Ext { public static void Mark(this HtmlTextWriter w) { } } }\n";

    private const string Caller =
        "using System.Web.UI;\nnamespace Tidewater.Web { class Badge { void Render(HtmlTextWriter w) => w.Mark(); } }\n";

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));
        var after = Applied(before, changes);

        var expected = Folder("after");
        after.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.Keys.Append("SystemWebUI.cs").Order(StringComparer.Ordinal));
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        after["SystemWebUI.cs"].ShouldContain("namespace Tidewater.Widgets.SystemWebUI\n");
        after["SystemWebUI.cs"].ShouldContain("Copyright (c) Microsoft Corporation");
        after["SystemWebUI.cs"].ShouldNotContain("Quelvo.Shims");
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Keeps_the_files_line_endings_in_the_shim()
    {
        var changes = _codemod.Apply(Project(ProjectFile, Library, ("A.cs", "using System.Web.UI;\r\nclass A { HtmlTextWriter W; }\r\n")));

        changes.Files["SystemWebUI.cs"]!.ShouldContain("\r\n");
        changes.Files["SystemWebUI.cs"]!.Replace("\r\n", "", StringComparison.Ordinal).ShouldNotContain("\n");
    }

    [Fact]
    public void A_project_uses_the_copy_of_the_reference_that_uses_the_type()
    {
        var core = Project("Tidewater.Core.csproj", Library, ("Ext.cs", Extension));
        var web = Project("Tidewater.Web.csproj", References("Tidewater.Core"), ("Badge.cs", Caller)) with { References = [core] };

        var changes = _codemod.Apply(web);

        changes.Files.Keys.ShouldBe(["Badge.cs"]);
        changes.Files["Badge.cs"].ShouldBe(Caller.Replace("using System.Web.UI;", "using Tidewater.Core.SystemWebUI;", StringComparison.Ordinal));
    }

    [Fact]
    public void The_choice_does_not_depend_on_whether_the_reference_was_migrated_first()
    {
        var core = Project("Tidewater.Core.csproj", Library, ("Ext.cs", Extension));
        var migratedCore = new ProjectSnapshot(core.ProjectFile, Applied(core.Files, _codemod.Apply(core)));
        var web = Project("Tidewater.Web.csproj", References("Tidewater.Core"), ("Badge.cs", Caller));

        var before = _codemod.Apply(web with { References = [core] });
        var after = _codemod.Apply(web with { References = [migratedCore] });

        migratedCore.Files.Keys.ShouldContain("SystemWebUI.cs");
        after.Files.ShouldBe(before.Files);
    }

    [Fact]
    public void Of_several_references_that_use_the_type_it_takes_the_one_the_others_build_on()
    {
        var core = Project("Tidewater.Core.csproj", Library, ("Ext.cs", Extension));
        var framework = Project("Tidewater.Framework.csproj", References("Tidewater.Core"), ("R.cs", Caller.Replace("Tidewater.Web", "Tidewater.Framework", StringComparison.Ordinal)));
        var web = Project("Tidewater.Web.csproj", References("Tidewater.Framework", "Tidewater.Core"), ("Badge.cs", Caller))
            with { References = [framework, core] };

        var changes = _codemod.Apply(web);

        changes.Files["Badge.cs"]!.ShouldContain("using Tidewater.Core.SystemWebUI;");
        changes.Files.Keys.ShouldNotContain("SystemWebUI.cs");
    }

    [Fact]
    public void A_reference_that_only_mentions_the_type_in_a_comment_has_no_copy()
    {
        var core = Project("Tidewater.Core.csproj", Library, ("Ext.cs", "// Used to take an HtmlTextWriter.\nclass Ext { }\n"));
        var web = Project("Tidewater.Web.csproj", References("Tidewater.Core"), ("Badge.cs", Caller)) with { References = [core] };

        var changes = _codemod.Apply(web);

        changes.Files.Keys.ShouldContain("SystemWebUI.cs");
        changes.Files["Badge.cs"]!.ShouldContain("using Tidewater.Web.SystemWebUI;");
    }

    [Fact]
    public void Adds_a_using_to_a_file_that_names_the_type_without_one()
    {
        var changes = _codemod.Apply(Project(ProjectFile, Library, ("A.cs", "using System.IO;\nnamespace Tidewater.Widgets { class A { HtmlTextWriter W; } }\n")));

        changes.Files["A.cs"].ShouldBe("using System.IO;\nusing Tidewater.Widgets.SystemWebUI;\nnamespace Tidewater.Widgets { class A { HtmlTextWriter W; } }\n");
    }

    [Fact]
    public void Leaves_a_project_that_declares_its_own_HtmlTextWriter()
    {
        var changes = _codemod.Apply(Project(ProjectFile, Library,
            ("HtmlTextWriter.cs", "namespace Tidewater { public class HtmlTextWriter { } }\n"),
            ("A.cs", "namespace Tidewater { class A { HtmlTextWriter W; } }\n")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("already declares");
    }

    [Theory]
    [InlineData("<Project ToolsVersion=\"15.0\">\n</Project>\n", "using System.Web.UI;\nclass A { HtmlTextWriter W; }\n")]
    [InlineData(Library, "// HtmlTextWriter is gone.\nclass A { }\n")]
    [InlineData(Library, "using System.Web.UI;\nclass A : Page { }\n")]
    public void Leaves_projects_that_do_not_need_it(string projectText, string source)
    {
        var project = Project(ProjectFile, projectText, ("A.cs", source));

        _codemod.Apply(project).IsEmpty.ShouldBeTrue();
    }
}
