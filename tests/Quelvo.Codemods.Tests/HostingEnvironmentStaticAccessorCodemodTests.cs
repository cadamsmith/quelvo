namespace Quelvo.Codemods.Tests;

public class HostingEnvironmentStaticAccessorCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HostingEnvironmentStaticAccessor");
    private const string ProjectFile = "Quay.Shared.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";
    private const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";

    private readonly HostingEnvironmentStaticAccessorCodemod _codemod = new();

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

    private static ProjectSnapshot Project(string code, string projectText = Library, Dictionary<string, string>? more = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code };
        foreach (var (path, text) in more ?? [])
        {
            files[path] = text;
        }

        return new ProjectSnapshot("App.csproj", files);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(2);
        changes.Notes[0].ShouldStartWith("Data/ArchiveStore.cs: line 26: HttpRuntime.AppDomainAppVirtualPath is left");
        changes.Notes[1].ShouldBe("Quay.Shared.csproj: HostingEnvironment.MapPath and HttpRuntime.AppDomainAppPath go through "
                                  + "Quay.Shared.CurrentWebHostEnvironment now (ADR 0171). Each app that runs this code adds, right after "
                                  + "builder.Build(): global::Quay.Shared.CurrentWebHostEnvironment.Configure(app.Environment);");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        var twice = _codemod.Apply(new ProjectSnapshot(ProjectFile, once));

        twice.Files.ShouldBeEmpty();
        twice.Notes.ShouldAllBe(n => n.Contains("AppDomainAppVirtualPath is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Writes_the_holder_for_static_code_server_mappath_pointed_at_it()
    {
        // server-mappath writes CurrentWebHostEnvironment.Value for HttpContext.Current.Server.MapPath in static code (ADR 0231).
        const string code = "namespace App.Infrastructure\n{\n    public static class Paths\n    {\n"
                            + "        public static string P => System.IO.Path.Combine(CurrentWebHostEnvironment.Value.ContentRootPath, \"App_Data\");\n    }\n}\n";
        var project = Project(code, "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <RootNamespace>App</RootNamespace>\n  </PropertyGroup>\n</Project>\n");

        var changes = _codemod.Apply(project);

        changes.Files.Keys.ShouldBe(["CurrentWebHostEnvironment.cs"]);
        changes.Files["CurrentWebHostEnvironment.cs"]!.ShouldContain("namespace App");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("global::App.CurrentWebHostEnvironment.Configure(app.Environment);");
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(project.Files, changes))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void In_a_web_project_rewrites_static_code_and_leaves_instance_code_to_server_mappath()
    {
        const string code = "using System.Web.Hosting;\n\nnamespace App\n{\n    public class C\n    {\n"
                            + "        public string A(string p) => HostingEnvironment.MapPath(p);\n"
                            + "        public static string B(string p) => HostingEnvironment.MapPath(p);\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, Web));

        changes.Files["Code.cs"].ShouldBe(code.Replace("static string B(string p) => HostingEnvironment", "static string B(string p) => CurrentWebHostEnvironment", StringComparison.Ordinal));
        changes.Files.Keys.ShouldContain("CurrentWebHostEnvironment.cs");
    }

    [Fact]
    public void Configures_the_holder_in_a_Program_cs_that_global_asax_program_wrote()
    {
        var program = GlobalAsaxProgramCodemod.Header + "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n";
        const string code = "namespace App\n{\n    public static class C\n    {\n        public static string P(string p) => System.Web.Hosting.HostingEnvironment.MapPath(p);\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, Web, new() { ["Program.cs"] = program }));

        changes.Files["Program.cs"].ShouldBe(program.Replace("var app = builder.Build();\n",
            "var app = builder.Build();\n// Library and static code map paths through it (ADR 0171).\nglobal::App.CurrentWebHostEnvironment.Configure(app.Environment);\n",
            StringComparison.Ordinal));
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Bin_directory_moves_anywhere_without_a_holder()
    {
        const string code = "using System;\n\nnamespace App\n{\n    public class C\n    {\n        public string P() => System.Web.HttpRuntime.BinDirectory;\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, Web));

        changes.Files.Keys.ShouldBe(["Code.cs"]);
        changes.Files["Code.cs"].ShouldBe(code.Replace("System.Web.HttpRuntime.BinDirectory", "AppContext.BaseDirectory", StringComparison.Ordinal));
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void A_project_with_its_own_holder_is_left_with_a_note()
    {
        const string code = "public static class C { public static string P(string p) => HostingEnvironment.MapPath(p); }\n";

        var changes = _codemod.Apply(Project(code, more: new() { ["Holder.cs"] = "public static class CurrentWebHostEnvironment { }\n" }));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("already has a CurrentWebHostEnvironment");
    }

    [Theory]
    [InlineData("public class C { public bool P(Other o) => o.IsHosted; }\n")]
    // Other types' MapPath, and MapPath with more arguments.
    [InlineData("public class C { public string P(Server s) => s.MapPath(\"~/a\"); }\n")]
    [InlineData("public class C { public string P() => Other.HostingEnvironment.MapPath(\"~/a\"); }\n")]
    public void Leaves_what_is_not_an_exact_match(string code)
    {
        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void A_library_without_the_shared_framework_gets_a_note()
    {
        const string code = "public static class C { public static string P(string p) => HostingEnvironment.MapPath(p); }\n";

        var changes = _codemod.Apply(Project(code, "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"));

        changes.Notes.ShouldContain(n => n.Contains("needs <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_projects_that_are_not_SDK_style()
    {
        _codemod.Apply(Project("public static class C { public static string P(string p) => HostingEnvironment.MapPath(p); }\n", "<Project ToolsVersion=\"15.0\" />\n"))
            .ShouldBeSameAs(ProjectChanges.None);
    }
}
