using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods.Tests;

public class ServerMapPathCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ServerMapPath");

    private readonly ServerMapPathCodemod _codemod = new();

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

    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />";

    private static ProjectSnapshot Project(string code, string projectText = WebProject, params string[] otherFiles)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = projectText,
            ["Code.cs"] = code,
        };
        foreach (var other in otherFiles)
        {
            files[other] = "";
        }

        return new ProjectSnapshot("App.csproj", files);
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Files.Keys.Order().ShouldBe(["Controllers/LabelsController.cs", "Controllers/PhotosController.cs", "Infrastructure/ExportFolder.cs", "Infrastructure/LabelFiles.cs", "Services/PlantCatalog.cs"]);
        changes.Notes.Count.ShouldBe(2);
        changes.Notes.ShouldContain(n => n.StartsWith("Controllers/PhotosController.cs: line 30: `Server.MapPath(\"~/Exports\")` is left", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Infrastructure/ExportFolder.cs: line 7: ", StringComparison.Ordinal) && n.Contains("CurrentWebHostEnvironment", StringComparison.Ordinal));
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before)));

        _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", once)).IsEmpty.ShouldBeTrue();
    }

    [Theory]
    [InlineData("~/Content/site.css", "Path.Combine(_environment.WebRootPath, \"Content/site.css\")", "wwwroot/Content/site.css")]
    [InlineData("~/Reports", "Path.Combine(_environment.ContentRootPath, \"Reports\")", "wwwroot/site.css", "Reports/q1.rdlc")]
    [InlineData("~/app_data/x.db", "Path.Combine(_environment.ContentRootPath, \"app_data/x.db\")")]
    [InlineData("~/", "_environment.ContentRootPath")]
    [InlineData("~/App_Data/", "Path.Combine(_environment.ContentRootPath, \"App_Data/\")")]
    public void Picks_the_root_from_where_the_folder_is(string virtualPath, string expected, params string[] otherFiles)
    {
        var project = Project($"public class C {{ public string P() => Server.MapPath(\"{virtualPath}\"); }}\n", WebProject, otherFiles);

        var changes = _codemod.Apply(project);

        changes.Files["Code.cs"]!.ShouldContain($"public string P() => {expected};");
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    // Before the static files step: nothing says whether Content will move.
    [InlineData("~/Content/site.css", "Content/site.css")]
    // In both places, or in neither.
    [InlineData("~/Content/site.css", "Content/site.css", "wwwroot/Content/site.css")]
    [InlineData("~/Exports", "wwwroot/site.css")]
    public void Leaves_a_call_with_a_note_when_the_project_does_not_say_where_the_folder_is(string virtualPath, params string[] otherFiles)
    {
        var project = Project($"public class C {{ public string P() => Server.MapPath(\"{virtualPath}\"); }}\n", WebProject, otherFiles);

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith($"Code.cs: line 1: `Server.MapPath(\"{virtualPath}\")` is left");
    }

    [Fact]
    public void Keeps_a_trailing_slash_that_more_text_is_joined_to()
    {
        var project = Project("public class C { public string P(string x) => Server.MapPath(\"~/App_Data/\") + x; }\n");

        _codemod.Apply(project).Files["Code.cs"]!.ShouldContain("=> Path.Combine(_environment.ContentRootPath, \"App_Data/\") + x;");
    }

    [Fact]
    public void Notes_only_calls_in_classes_it_could_rewrite()
    {
        var project = Project("public partial class C { public string P() => Server.MapPath(\"~/Exports\"); }\n", WebProject, "wwwroot/site.css");

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Adds_the_usings_where_the_file_has_none_and_skips_System_IO_with_implicit_usings()
    {
        var code = "namespace Garden;\n\npublic class C\n{\n    public string P() => Server.MapPath(\"~/App_Data\");\n}\n";

        _codemod.Apply(Project(code)).Files["Code.cs"]!.ShouldStartWith("using Microsoft.AspNetCore.Hosting;\nusing System.IO;\n\nnamespace Garden;");

        var implicitUsings = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>";
        _codemod.Apply(Project(code, implicitUsings)).Files["Code.cs"]!.ShouldStartWith("using Microsoft.AspNetCore.Hosting;\n\nnamespace Garden;");
    }

    [Fact]
    public void Notes_a_project_that_is_not_a_web_project()
    {
        var project = Project("using System.IO;\n\npublic class C { public string P() => HttpContext.Current.Server.MapPath(\"~/App_Data\"); }\n",
            "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var changes = _codemod.Apply(project);

        changes.Files["Code.cs"]!.ShouldContain("Path.Combine(_environment.ContentRootPath, \"App_Data\")");
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("App.csproj: IWebHostEnvironment needs <FrameworkReference");
    }

    [Theory]
    // Arguments that are not a ~ literal and not a value read from a member.
    [InlineData("public class C { public string P() => Server.MapPath(Folder()); }")]
    [InlineData("public class C { public string P() => Server.MapPath(Settings.Get(\"Folder\")); }")]
    [InlineData("public class C { public string P(string x) => Server.MapPath(\"~/App_Data/\" + x); }")]
    [InlineData("public class C { public string P(string x) => Server.MapPath(x ?? \"~/\" + Name); }")]
    [InlineData("public class C { public string P(string x) => Server.MapPath(Settings[Key()] ?? \"~/x\"); }")]
    [InlineData("public class C { public string P(string x) => Server.MapPath(x ?? $\"~/{Name}\"); }")]
    [InlineData("public class C { public string P() => Server.MapPath(\"/App_Data\"); }")]
    [InlineData("public class C { public string P() => Server.MapPath(\"App_Data\"); }")]
    [InlineData("public class C { public string P() => Server.MapPath(\"~/App_Data/../x\"); }")]
    [InlineData("public class C { public string P() => Server.MapPath($\"~/App_Data\"); }")]
    // The application root joined to more text: the trailing separator may differ.
    [InlineData("public class C { public string P(string x) => Server.MapPath(\"~/\") + x; }")]
    [InlineData("public class C { public string P(string x) => $\"{Server.MapPath(\"~\")}/{x}\"; }")]
    // Receivers that are not the System.Web ones.
    [InlineData("public class C { public string P() => RequestInfo.MapPath(\"~/App_Data\"); }")]
    [InlineData("public class C { public string P() => context.Server.MapPath(\"~/App_Data\"); }")]
    // Where a constructor parameter does not reach.
    [InlineData("public class C { private readonly string _p = HostingEnvironment.MapPath(\"~/App_Data\"); }")]
    [InlineData("public partial class C { public string P() => Server.MapPath(\"~/App_Data\"); }")]
    [InlineData("public class C { public string P(string environment) => Server.MapPath(\"~/App_Data\"); }")]
    [InlineData("public class Default : Page { void Page_Load() { var p = Server.MapPath(\"~/App_Data\"); } }")]
    [InlineData("public class MvcApplication : HttpApplication { void Application_Start() { var p = Server.MapPath(\"~/App_Data\"); } }")]
    [InlineData("public class C { [Fact] public void P() { var p = Server.MapPath(\"~/App_Data\"); } }")]
    public void Leaves_other_code_alone(string code)
    {
        var changes = _codemod.Apply(Project(code + "\n"));

        changes.Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("HostingEnvironment.ApplicationPhysicalPath")]
    [InlineData("System.Web.Hosting.HostingEnvironment.ApplicationPhysicalPath")]
    [InlineData("HttpRuntime.AppDomainAppPath")]
    public void Rewrites_the_application_root_property_to_the_content_root(string property)
    {
        var project = Project($"public class C {{ public string P() => Path.Combine({property}, \"Setup\"); }}\n");

        var changes = _codemod.Apply(project);

        changes.Files["Code.cs"]!.ShouldContain("public string P() => Path.Combine(_environment.ContentRootPath, \"Setup\");");
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Gives_each_use_of_a_root_local_its_own_root_when_every_use_names_its_folder()
    {
        // ADR 0109: one local for both roots, each Path.Combine naming a folder the project places.
        var code = "public class C\n{\n    public void P()\n    {\n        var root = HostingEnvironment.ApplicationPhysicalPath;\n"
                   + "        var pics = new DirectoryInfo(Path.Combine(root, \"Pics\"));\n"
                   + "        var zip = Path.Combine(root, \"Setup\", \"Items.zip\");\n    }\n}\n";
        var project = Project(code, WebProject, "wwwroot/Pics/1.png", "Setup/Items.zip");

        var changes = _codemod.Apply(project);

        var rewritten = changes.Files["Code.cs"]!;
        rewritten.ShouldContain("var root = _environment.ContentRootPath;");
        rewritten.ShouldContain("var pics = new DirectoryInfo(Path.Combine(_environment.WebRootPath, \"Pics\"));");
        rewritten.ShouldContain("var zip = Path.Combine(root, \"Setup\", \"Items.zip\");");
        changes.Notes.ShouldBeEmpty();
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(project.Files, changes))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // A use that is not Path.Combine(root, "Folder"), a folder the project does not place, a moved folder named elsewhere.
    [InlineData("var root = HostingEnvironment.ApplicationPhysicalPath; var a = Path.Combine(root, \"Pics\"); var b = root + \"x\";")]
    [InlineData("var root = HostingEnvironment.ApplicationPhysicalPath; var a = Path.Combine(root, \"Pics\"); var b = Path.Combine(root, \"Made\");")]
    [InlineData("var root = HostingEnvironment.ApplicationPhysicalPath; var a = Path.Combine(root, \"Setup\"); var b = \"Pics\";")]
    [InlineData("var root = HostingEnvironment.ApplicationPhysicalPath; root = Path.Combine(root, \"Setup\"); var a = Path.Combine(root, \"Pics\");")]
    public void Leaves_a_root_local_whose_uses_do_not_all_name_their_folder_with_a_note(string body)
    {
        var project = Project("public class C\n{\n    public void P()\n    {\n        " + body + "\n    }\n}\n", WebProject, "wwwroot/Pics/1.png", "Setup/Items.zip");

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("which moved under wwwroot/");
    }

    [Fact]
    public void Leaves_an_application_root_used_with_a_folder_that_moved_under_wwwroot_with_a_note()
    {
        var project = Project("public class C\n{\n    public string P() => Path.Combine(HostingEnvironment.ApplicationPhysicalPath, \"Pics\");\n}\n",
            WebProject, "wwwroot/Pics/1.png");

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Code.cs: line 3: `HostingEnvironment.ApplicationPhysicalPath` is left: the method also builds paths to \"Pics\", which moved "
            + "under wwwroot/. Use IWebHostEnvironment.WebRootPath for those and ContentRootPath for the rest.");
    }

    [Fact]
    public void Makes_private_static_methods_that_only_instance_code_calls_instance_methods()
    {
        var code = """
            public class Seeder
            {
                public void Seed() { Load(); }

                private static string[] Load() => Read("a.csv");

                static string[] Read(string name) => File.ReadAllLines(Path.Combine(HostingEnvironment.ApplicationPhysicalPath, name));
            }

            """;

        var rewritten = _codemod.Apply(Project(code)).Files["Code.cs"]!;

        rewritten.ShouldContain("    private string[] Load() => Read(\"a.csv\");");
        rewritten.ShouldContain("    string[] Read(string name) => File.ReadAllLines(Path.Combine(_environment.ContentRootPath, name));");
        rewritten.ShouldContain("public Seeder(IWebHostEnvironment environment)");
    }

    [Theory]
    // A caller that is not private, or that reaches the method through the type name.
    [InlineData("public class C { public static string Root() => Read(); private static string Read() => HostingEnvironment.ApplicationPhysicalPath; }")]
    [InlineData("public class C { public string P() => C.Read(); private static string Read() => HostingEnvironment.ApplicationPhysicalPath; }")]
    // Called from a static field initializer, or overloaded.
    [InlineData("public class C { private static readonly string R = Read(); private static string Read() => HostingEnvironment.ApplicationPhysicalPath; }")]
    [InlineData("public class C { public string P() => Read(); private static string Read() => HostingEnvironment.ApplicationPhysicalPath; private static string Read(int x) => \"\"; }")]
    // An extension method, or a method of a static class.
    [InlineData("public static class C { public static string P(this string s) => Read(); private static string Read() => HostingEnvironment.ApplicationPhysicalPath; }")]
    // The root joined to more text.
    [InlineData("public class C { public string P() => HostingEnvironment.ApplicationPhysicalPath + \"x\"; }")]
    public void Leaves_static_and_joined_application_roots_alone(string code)
    {
        _codemod.Apply(Project(code + "\n")).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("x")]
    [InlineData("Settings.Folder")]
    [InlineData("_folder")]
    // A setting read by key, with or without a fallback (ADR 0105).
    [InlineData("Settings[\"Folder\"]")]
    [InlineData("Settings[\"Folder\"] ?? \"~/App_Data/exports\"")]
    [InlineData("_folder ?? x")]
    public void Maps_a_path_known_only_at_run_time_through_a_helper(string argument)
    {
        var code = $"public class C {{ private string _folder; public string P(string x) => Server.MapPath({argument}); }}\n";

        var changes = _codemod.Apply(Project(code));

        var rewritten = changes.Files["Code.cs"]!;
        rewritten.ShouldContain($"public string P(string x) => MapVirtualPath(_environment, {argument});");
        rewritten.ShouldContain("private static string MapVirtualPath(IWebHostEnvironment environment, string virtualPath)");
        rewritten.ShouldContain("using System;");
        changes.Notes.ShouldBeEmpty();
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(Project(code).Files, changes))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // Server.MapPath took "\\" as well as "/": Bonobo's Web.config has "~\\App_Data\\config.xml".
    [InlineData("~\\App_Data\\config.xml")]
    [InlineData("~/App_Data/config.xml")]
    [InlineData("~/App_Data\\config.xml")]
    public void The_helper_maps_a_path_with_either_separator(string virtualPath)
    {
        var rewritten = _codemod.Apply(Project("public class C\n{\n    public string P(string x) => Server.MapPath(x);\n}\n")).Files["Code.cs"]!;
        var helper = CSharpSyntaxTree.ParseText(rewritten, cancellationToken: TestContext.Current.CancellationToken).GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "MapVirtualPath");
        var source = "using System; using System.IO;\n"
            + "public interface IWebHostEnvironment { string ContentRootPath { get; } string WebRootPath { get; } }\n"
            + "public sealed class Environment(string root) : IWebHostEnvironment { public string ContentRootPath => root; public string WebRootPath => Path.Combine(root, \"wwwroot\"); }\n"
            + "public static class Helper {\n" + helper.ToFullString().Replace("private static", "public static", StringComparison.Ordinal) + "}\n";
        var compilation = CSharpCompilation.Create("Helper", [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(a => MetadataReference.CreateFromFile(a)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        var assembly = Assembly.Load(stream.ToArray());
        var root = Path.Combine(Path.GetTempPath(), "quelvo-mappath");
        var environment = Activator.CreateInstance(assembly.GetType("Environment")!, root);

        var mapped = (string)assembly.GetType("Helper")!.GetMethod("MapVirtualPath")!.Invoke(null, [environment, virtualPath])!;

        Path.GetFullPath(mapped).ShouldBe(Path.GetFullPath(Path.Combine(root, "App_Data", "config.xml")));
    }

    [Fact]
    public void Gives_a_static_method_the_environment_as_a_parameter_when_every_caller_can_pass_it()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["Exports.cs"] = "public static class Exports\n{\n    public static string Folder(string sub) => Path.Combine(HostingEnvironment.MapPath(\"~/App_Data\"), sub);\n}\n",
            ["A.cs"] = "public class A { public string P() => Exports.Folder(\"a\"); }\n",
            ["B.cs"] = "public class B { private readonly IWebHostEnvironment env; public B(IWebHostEnvironment env) { this.env = env; } public string P() => Exports.Folder(\"b\"); }\n",
        };

        var changes = _codemod.Apply(new ProjectSnapshot("App.csproj", files));

        changes.Files["Exports.cs"]!.ShouldContain(
            "public static string Folder(IWebHostEnvironment environment, string sub) => Path.Combine(Path.Combine(environment.ContentRootPath, \"App_Data\"), sub);");
        changes.Files["A.cs"]!.ShouldContain("public string P() => Exports.Folder(_environment, \"a\");");
        changes.Files["B.cs"]!.ShouldContain("public string P() => Exports.Folder(env, \"b\");");
        changes.Files["B.cs"]!.ShouldNotContain("public B(IWebHostEnvironment env, IWebHostEnvironment environment)");
    }

    [Theory]
    // A caller in a static member, or in the helper's own class.
    [InlineData("public class A { public static string P() => Exports.Write(); }")]
    [InlineData("public class A { public string P() => Exports.Write(); }", "public static class Exports { public static string Write() => HostingEnvironment.MapPath(Settings.Folder); public static string Again() => Write(); }")]
    // A method group, a qualified or using-static call, a caller class the environment cannot be injected into.
    [InlineData("public class A { public Func<string> P() => Exports.Write; }")]
    [InlineData("public class A { public string P() => Garden.Exports.Write(); }")]
    [InlineData("using static Exports;\npublic class A { public string P() => Write(); }")]
    [InlineData("public partial class A { public string P() => Exports.Write(); }")]
    // An overload, or nothing calls it.
    [InlineData("public class A { }", "public static class Exports { public static string Write() => HostingEnvironment.MapPath(Settings.Folder); public static string Write(int x) => \"\"; }")]
    [InlineData("public class A { }")]
    public void Leaves_a_static_method_whose_callers_cannot_all_pass_the_environment(string caller, string? helper = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["Exports.cs"] = (helper ?? "public static class Exports { public static string Write() => HostingEnvironment.MapPath(Settings.Folder); }") + "\n",
            ["A.cs"] = caller + "\n",
        };

        _codemod.Apply(new ProjectSnapshot("App.csproj", files)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_views_and_projects_without_MapPath_alone()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["Views/_ViewStart.cshtml"] = "@{ Layout = File.Exists(Server.MapPath(\"~/App_Data/x\")) ? \"a\" : \"b\"; }",
            ["Code.cs"] = "public class C { }\n",
        };
        var project = new ProjectSnapshot("App.csproj", files);

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    private const string Holder = "namespace Harbor.Web\n{\n    public static class CurrentHttpContext\n    {\n    }\n}\n";

    private const string StaticHelper = """
        namespace Harbor.Web.Infrastructure
        {
            public static class Paths
            {
                public static string Map(string virtualPath)
                {
                    return HttpContext.Current.Server.MapPath(virtualPath);
                }
            }

            public static class Log
            {
                public static string File() => Paths.Map("~/App_Data/log.txt");
            }
        }

        """;

    [Fact]
    public void Reads_the_environment_from_the_startup_holder_in_static_code_no_instance_reaches()
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["CurrentHttpContext.cs"] = Holder,
            ["Infrastructure/Paths.cs"] = StaticHelper,
        });

        var changes = _codemod.Apply(project);

        var rewritten = changes.Files["Infrastructure/Paths.cs"].ShouldNotBeNull();
        foreach (var used in new[] { "Microsoft.AspNetCore.Hosting", "System", "System.IO" })
        {
            rewritten.ShouldContain($"using {used};\n");
        }

        rewritten.ShouldNotContain("using Harbor.Web;");
        // Server.MapPath also worked in Application_Start, outside a request (ADR 0231).
        rewritten.ShouldNotContain("Microsoft.Extensions.DependencyInjection");
        rewritten.ShouldContain("return MapVirtualPath(CurrentWebHostEnvironment.Value, virtualPath);");
        rewritten.ShouldContain("private static string MapVirtualPath(IWebHostEnvironment environment, string virtualPath)");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("Infrastructure/Paths.cs: line 7: `HttpContext.Current.Server.MapPath(virtualPath)` now reads IWebHostEnvironment from CurrentWebHostEnvironment, which the app sets at startup");
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(project.Files, changes))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Reads_the_environment_from_the_startup_holder_in_a_class_the_project_creates_with_new()
    {
        // Bonobo: a path resolver kept in a static field, a reporter a controller creates.
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["Resolver.cs"] = "using System.Web.Hosting;\n\nnamespace Harbor.Web\n{\n    public class Resolver\n    {\n        public string Resolve(string path) => HostingEnvironment.MapPath(path);\n    }\n}\n",
            ["Settings.cs"] = "namespace Harbor.Web\n{\n    public static class Settings\n    {\n        private static Resolver resolver = new Resolver();\n    }\n}\n",
        });

        var changes = _codemod.Apply(project);

        var rewritten = changes.Files["Resolver.cs"].ShouldNotBeNull();
        rewritten.ShouldContain("public string Resolve(string path) => MapVirtualPath(CurrentWebHostEnvironment.Value, path);");
        rewritten.ShouldNotContain("public Resolver(");
        changes.Files.Keys.ShouldNotContain("Settings.cs");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("the project creates Resolver with new");
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(project.Files, changes))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // HostingEnvironment worked outside a request: reading the request's services would add a failure.
    [InlineData("HostingEnvironment.MapPath(virtualPath)", true)]
    public void Leaves_static_code_without_a_request_to_read_from(string call, bool holder)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["Infrastructure/Paths.cs"] = StaticHelper.Replace("HttpContext.Current.Server.MapPath(virtualPath)", call, StringComparison.Ordinal),
        };
        if (holder)
        {
            files["CurrentHttpContext.cs"] = Holder;
        }

        _codemod.Apply(new ProjectSnapshot("App.csproj", files)).Files.ShouldBeEmpty();
    }
}
