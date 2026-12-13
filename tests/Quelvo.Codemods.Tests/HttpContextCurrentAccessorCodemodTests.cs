namespace Quelvo.Codemods.Tests;

public class HttpContextCurrentAccessorCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpContextCurrentAccessor");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";
    private const string Reads = "namespace App { public static class C { public static object P() => HttpContext.Current; } }\n";

    private readonly HttpContextCurrentAccessorCodemod _codemod = new();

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

    private static ProjectSnapshot Project(string projectText = Library, string code = Reads, string path = "App.csproj") =>
        new(path, new Dictionary<string, string>(StringComparer.Ordinal) { [path] = projectText, ["Code.cs"] = code });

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

        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Quay.Portal.csproj: HttpContext.Current now reads Quay.Portal.CurrentHttpContext.Value, which throws until each app that "
            + "uses this library calls it once at startup: builder.Services.AddHttpContextAccessor(); and, after builder.Build(), "
            + "Quay.Portal.CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>()); (ADR 0096).");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Puts_the_holder_beside_the_project_file_in_its_RootNamespace()
    {
        var project = Library.Replace("<ItemGroup>", "<PropertyGroup><RootNamespace>Harbor.Core</RootNamespace></PropertyGroup>\n  <ItemGroup>");
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { ["src/Lib/Lib.csproj"] = project, ["src/Lib/Code.cs"] = Reads };

        var changes = _codemod.Apply(new ProjectSnapshot("src/Lib/Lib.csproj", files));

        changes.Files["src/Lib/CurrentHttpContext.cs"]!.ShouldContain("namespace Harbor.Core\n");
        changes.Files["src/Lib/Code.cs"]!.ShouldStartWith("using Harbor.Core;\n");
    }

    [Theory]
    // A library without ASP.NET Core's framework, an old-style project.
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    [InlineData("<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\" />\n")]
    public void Leaves_projects_that_are_not_libraries_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project(projectText)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // Through an alias also used as a type, or another type's Current.
    [InlineData("using Ctx = System.Web.HttpContext;\nnamespace App { public static class C { public static object P() { Ctx c = Ctx.Current; return c; } } }\n")]
    [InlineData("namespace App { public static class C { public static object P() => Other.HttpContext.Current; } }\n")]
    // Set, not read: a test installing a fake context.
    [InlineData("namespace App { public class Facts { public void Setup(object fake) { HttpContext.Current = fake; } } }\n")]
    public void Leaves_reads_it_cannot_tell_are_System_Web(string code)
    {
        _codemod.Apply(Project(code: code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_project_that_already_has_a_CurrentHttpContext_with_a_note()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = Library,
            ["Code.cs"] = Reads,
            ["Web/CurrentHttpContext.cs"] = "namespace App.Web { public static class CurrentHttpContext { } }\n",
        };

        var changes = _codemod.Apply(new ProjectSnapshot("App.csproj", files));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("App.csproj: HttpContext.Current is left: the project already has a CurrentHttpContext");
    }

    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <RootNamespace>Harbor.Web</RootNamespace>\n  </PropertyGroup>\n</Project>\n";

    private const string WebCode =
        "using System.Web;\n\nnamespace Harbor.Web.Infrastructure\n{\n    public static class Headers\n    {\n"
        + "        public static object Origin() => HttpContext.Current.Request;\n"
        + "        public static string Map(string p) => HttpContext.Current.Server.MapPath(p);\n"
        + "        public static object Cached(string k) => HttpContext.Current?.Cache[k];\n    }\n\n"
        + "    public class Tracker\n    {\n        public object Now() => HttpContext.Current;\n        public static object Static() => HttpContext.Current;\n    }\n\n"
        + "    public class PingController : Controller\n    {\n        public object Here() => HttpContext.Current;\n    }\n}\n";

    [Fact]
    public void In_a_web_project_rewrites_code_outside_controllers_and_says_Program_cs_sets_it_up()
    {
        var project = new ProjectSnapshot("Harbor.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Infrastructure/Headers.cs"] = WebCode,
        });

        var changes = _codemod.Apply(project);

        // A controller has its own HttpContext (ADR 0228); Server and Cache are other codemods' (ADR 0113).
        changes.Files["Infrastructure/Headers.cs"].ShouldBe(WebCode
            .Replace("using System.Web;\n", "using System.Web;\nusing Microsoft.AspNetCore.Http;\n", StringComparison.Ordinal)
            .Replace("Origin() => HttpContext.Current.Request", "Origin() => CurrentHttpContext.Value.Request", StringComparison.Ordinal)
            .Replace("Static() => HttpContext.Current", "Static() => CurrentHttpContext.Value", StringComparison.Ordinal)
            .Replace("Now() => HttpContext.Current", "Now() => CurrentHttpContext.Value", StringComparison.Ordinal));
        changes.Files["CurrentHttpContext.cs"].ShouldNotBeNull().ShouldContain("namespace Harbor.Web\n");
        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Harbor.Web.csproj: HttpContext.Current outside controllers (Infrastructure/Headers.cs) now reads Harbor.Web.CurrentHttpContext.Value, which throws "
            + "until Program.cs calls builder.Services.AddHttpContextAccessor(); and, after builder.Build(), "
            + "Harbor.Web.CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());. global-asax-program adds both when it "
            + "writes Program.cs (ADR 0113).");

        var again = new ProjectSnapshot("Harbor.Web.csproj", Applied(project.Files, changes));
        _codemod.Apply(again).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Reads_through_an_alias_and_drops_it()
    {
        // ADR 0118: the .Server read is the later codemods', so it is spelled HttpContext.Current for them.
        const string code = """
            using System;
            using Ctx = System.Web.HttpContext;

            namespace Harbor.Web.Infrastructure
            {
                public static class RequestInfo
                {
                    public static bool InRequest => Ctx.Current != null;
                    public static string Agent => Ctx.Current?.Request.Headers["User-Agent"];
                    public static string Map(string path) => Ctx.Current.Server.MapPath(path);
                }

                public class Page
                {
                    public object Context() => Ctx.Current;
                }
            }

            """;
        var project = new ProjectSnapshot("Harbor.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Infrastructure/RequestInfo.cs"] = code,
        });

        var changes = _codemod.Apply(project);

        changes.Files["Infrastructure/RequestInfo.cs"].ShouldBe("""
            using System;

            namespace Harbor.Web.Infrastructure
            {
                public static class RequestInfo
                {
                    public static bool InRequest => CurrentHttpContext.Value != null;
                    public static string Agent => CurrentHttpContext.Value?.Request.Headers["User-Agent"];
                    public static string Map(string path) => HttpContext.Current.Server.MapPath(path);
                }

                public class Page
                {
                    public object Context() => CurrentHttpContext.Value;
                }
            }

            """);
        var again = new ProjectSnapshot("Harbor.Web.csproj", Applied(project.Files, changes));
        _codemod.Apply(again).IsEmpty.ShouldBeTrue();
    }

    [Theory]
    // The library already has its holder, or will get one from this codemod.
    [InlineData(true)]
    [InlineData(false)]
    public void In_a_web_project_shares_the_holder_of_a_library_it_references(bool written)
    {
        var library = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Core.csproj"] = Library.Replace("<ItemGroup>", "<PropertyGroup><RootNamespace>Harbor.Core</RootNamespace></PropertyGroup>\n  <ItemGroup>", StringComparison.Ordinal),
            ["Lib.cs"] = written ? "namespace Harbor.Core { public static class Lib { public static object P() => CurrentHttpContext.Value; } }\n"
                                 : "namespace Harbor.Core { public static class Lib { public static object P() => HttpContext.Current; } }\n",
        };
        if (written)
        {
            library["CurrentHttpContext.cs"] = "using System;\n\nnamespace Harbor.Core\n{\n    public static class CurrentHttpContext\n    {\n    }\n}\n";
        }

        var project = new ProjectSnapshot("Harbor.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Infrastructure/Headers.cs"] = "namespace Harbor.Web.Infrastructure\n{\n    public static class Headers\n    {\n        public static object Origin() => HttpContext.Current;\n    }\n}\n",
        })
        { References = [new ProjectSnapshot("Harbor.Core.csproj", library)] };

        var changes = _codemod.Apply(project);

        changes.Files.Keys.ShouldBe(["Infrastructure/Headers.cs"]);
        changes.Files["Infrastructure/Headers.cs"].ShouldBe(
            "using Harbor.Core;\n\nnamespace Harbor.Web.Infrastructure\n{\n    public static class Headers\n    {\n        public static object Origin() => CurrentHttpContext.Value;\n    }\n}\n");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("now reads Harbor.Core.CurrentHttpContext.Value");
    }

    [Fact]
    public void Names_the_holder_in_full_where_a_file_sees_another_librarys()
    {
        var library = new ProjectSnapshot("Harbor.Core/Harbor.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Core/Harbor.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n",
            ["Harbor.Core/CurrentHttpContext.cs"] = "namespace Harbor.Core\n{\n    public static class CurrentHttpContext { }\n}\n",
        });
        var other = new ProjectSnapshot("Harbor.Services/Harbor.Services.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Services/Harbor.Services.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n",
            ["Harbor.Services/CurrentHttpContext.cs"] = "namespace Harbor.Services\n{\n    public static class CurrentHttpContext { }\n}\n",
        });
        var code = "using Harbor.Services;\n\nnamespace Harbor.Web\n{\n    public class Tracker\n    {\n        public object Now() => HttpContext.Current;\n    }\n}\n";
        var project = new ProjectSnapshot("Harbor.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Tracker.cs"] = code,
        }) { References = [library, other] };

        var changes = _codemod.Apply(project);

        changes.Files["Tracker.cs"].ShouldBe(code.Replace("Now() => HttpContext.Current", "Now() => global::Harbor.Core.CurrentHttpContext.Value", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_instance_code_in_Global_asax_to_global_asax_program()
    {
        var project = new ProjectSnapshot("Harbor.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Global.asax.cs"] = "namespace Harbor.Web { public class RequestInfo { public override string ToString() => HttpContext.Current?.Request?.RawUrl; } }\n",
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_web_project_whose_reads_are_all_in_controllers_and_the_application()
    {
        var code = "namespace Harbor.Web { public class TrackerController : Controller { public object Now() => HttpContext.Current; } "
                   + "public class MvcApplication : System.Web.HttpApplication { public object Now() => HttpContext.Current; } }\n";
        _codemod.Apply(Project(WebProject, code)).ShouldBeSameAs(ProjectChanges.None);
    }

    private const string BuildCode = """
        namespace Harbor.Web
        {
            public static class Build
            {
                public static string Label()
                {
        #if DEBUG
                    var debugging = HttpContext.Current != null && HttpContext.Current.IsDebuggingEnabled;
                    return debugging ? "debug" : "plain";
        #else
                    return HttpContext.Current.Request.Path;
        #endif
                }
            }
        }

        """;

    private static ProjectSnapshot Debugging(string? baseDebug, params (string Name, string Compilation)[] transforms)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbor.Web.csproj"] = WebProject,
            ["Build.cs"] = BuildCode,
            ["Web.config"] = $"<configuration>\n  <system.web>\n    <compilation{(baseDebug is null ? "" : $" debug=\"{baseDebug}\"")} targetFramework=\"4.8\" />\n  </system.web>\n</configuration>\n",
        };
        foreach (var (name, compilation) in transforms)
        {
            files[$"Web.{name}.config"] = "<configuration xmlns:xdt=\"http://schemas.microsoft.com/XML-Document-Transform\">\n  <system.web>\n    "
                                          + compilation + "\n  </system.web>\n</configuration>\n";
        }

        return new ProjectSnapshot("Harbor.Web.csproj", files);
    }

    private const string Environment = "CurrentHttpContext.Value.RequestServices.GetRequiredService<IWebHostEnvironment>()";

    [Theory]
    // ADR 0126: <compilation debug> as each environment's transform leaves it.
    [InlineData("true", "", "", "true")]
    [InlineData("true", "Release", "<compilation xdt:Transform=\"RemoveAttributes(debug)\" />", "!(" + Environment + ".IsProduction())")]
    [InlineData(null, "Staging", "<compilation xdt:Transform=\"SetAttributes\" debug=\"true\" />", Environment + ".IsStaging()")]
    [InlineData("false", "Release", "<compilation xdt:Transform=\"SetAttributes\" targetFramework=\"4.8\" />", "false")]
    public void Rewrites_reads_only_a_Debug_build_compiles_and_IsDebuggingEnabled_from_compilation_debug(string? baseDebug, string environment, string compilation, string expected)
    {
        var project = environment.Length == 0 ? Debugging(baseDebug) : Debugging(baseDebug, (environment, compilation));

        var changes = _codemod.Apply(project);

        var rewritten = changes.Files["Build.cs"].ShouldNotBeNull();
        rewritten.ShouldContain($"            var debugging = CurrentHttpContext.Value != null && {expected};\n");
        rewritten.ShouldContain("            return CurrentHttpContext.Value.Request.Path;\n");
        if (expected.Contains("IWebHostEnvironment", StringComparison.Ordinal))
        {
            rewritten.ShouldStartWith("using Microsoft.AspNetCore.Hosting;\nusing Microsoft.Extensions.DependencyInjection;\nusing Microsoft.Extensions.Hosting;\n");
        }

        _codemod.Apply(new ProjectSnapshot(project.ProjectFile, Applied(project.Files, changes))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_IsDebuggingEnabled_a_transform_changes_some_other_way_with_a_note()
    {
        var changes = _codemod.Apply(Debugging("true", ("Release", "<compilation xdt:Transform=\"Replace\" debug=\"false\" />")));

        changes.Files["Build.cs"].ShouldNotBeNull().ShouldContain("CurrentHttpContext.Value != null && CurrentHttpContext.Value.IsDebuggingEnabled;");
        changes.Notes.ShouldContain(n => n.Contains("Build.cs: line 8: HttpContext.Current.IsDebuggingEnabled is left: Web.Release.config changes <compilation> other than", StringComparison.Ordinal));
    }
}
