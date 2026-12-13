namespace Quelvo.Codemods.Tests;

public class SessionTypedAccessCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SessionTypedAccess");
    private const string ProjectFile = "Harbor.Berths.csproj";

    private readonly SessionTypedAccessCodemod _codemod = new();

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

    private const string SessionSetUp = "builder.Services.AddSession();\n";

    private static ProjectSnapshot Project(string body, string? view = null, string program = SessionSetUp)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n",
            ["Program.cs"] = program,
            ["Controllers/HomeController.cs"] = "using Microsoft.AspNetCore.Http;\npublic class HomeController : Controller\n{\n" + body + "\n}\n",
        };
        if (view is not null)
        {
            files["Views/Home/Index.cshtml"] = view;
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
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        // ADR 0122: Manifest is read `as List<string>`, so it is stored as JSON.
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        var again = _codemod.Apply(new ProjectSnapshot(ProjectFile, once));
        again.Files.ShouldBeEmpty();
        again.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Rewrites_a_session_id_in_an_anonymous_object()
    {
        var changes = _codemod.Apply(Project("    public object P() => Json(new { Session = Session.SessionID });"));

        changes.Files["Controllers/HomeController.cs"]!.ShouldContain("Json(new { Session = HttpContext.Session.Id })");
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("var x = 4; Session[\"K\"] = x;", "SetInt32(\"K\", x)")]
    [InlineData("string x = Name(); Session[\"K\"] = x;", "SetString(\"K\", x)")]
    [InlineData("Session[\"K\"] = $\"{Name()}!\";", "SetString(\"K\", $\"{Name()}!\")")]
    [InlineData("Session[\"K\"] = Count().ToString();", "SetString(\"K\", Count().ToString())")]
    public void Types_a_key_from_its_stores(string store, string expected)
    {
        var changes = _codemod.Apply(Project("    public void P() { " + store + " }"));

        changes.Files["Controllers/HomeController.cs"]!.ShouldContain("HttpContext.Session." + expected);
    }

    [Theory]
    // ADR 0232: a nullable int, which SetInt32 cannot store; an object; a local assigned again.
    [InlineData("public void P(int? id) { Session[\"K\"] = id; } public object Q() => Session[\"K\"];")]
    [InlineData("public void P(Berth b) { Session[\"K\"] = b; } public object Q() => Session[\"K\"];")]
    [InlineData("public void P(bool b) { var x = 1; if (b) { x = 2; } Session[\"K\"] = x; }")]
    // Both types.
    [InlineData("public void P() { Session[\"K\"] = 1; } public void Q() { Session[\"K\"] = \"one\"; }")]
    // A comparison that was by reference, and stays one: the store keeps the object.
    [InlineData("public void P() { Session[\"K\"] = 1; } public bool Q(object o) => Session[\"K\"] == o;")]
    // ADR 0122: reads that disagree with each other or with the stores.
    [InlineData("public void P(Berth b) { Session[\"K\"] = b; } public object Q() => Session[\"K\"] as string; public object R() => Session[\"K\"] as Berth;")]
    [InlineData("public void P() { Session[\"K\"] = 1; } public object Q() => Session[\"K\"] as string;")]
    public void Keeps_a_key_it_cannot_type_as_objects_in_the_session_object_store(string body)
    {
        var changes = _codemod.Apply(Project("    " + body));

        var controller = changes.Files["Controllers/HomeController.cs"].ShouldNotBeNull();
        controller.ShouldNotContain("Session[");
        controller.ShouldContain("SessionObjects.Set(HttpContext, \"K\", ");
        changes.Files["SessionObjects.cs"].ShouldNotBeNull().ShouldContain("namespace App\n");
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("App.csproj: Session[\"K\"] holds objects (");
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(Project("    " + body).Files, changes))).Files.ShouldBeEmpty();
    }

    [Theory]
    // No store at all, a store that is not a statement of its own, and one in a view.
    [InlineData("public object Q() => Session[\"K\"];", null)]
    [InlineData("public void P(Berth b) { var x = Session[\"K\"] = b; }", null)]
    [InlineData("public void P(Berth b) { Session[\"K\"] = b; }", "@{ Session[\"K\"] = 2; }")]
    public void Leaves_a_key_it_cannot_type_whole_with_a_note(string body, string? view)
    {
        var changes = _codemod.Apply(Project("    " + body, view));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("App.csproj: Session[\"K\"] is left");
    }

    [Fact]
    public void Routes_each_read_and_write_of_an_object_key_through_the_store_controllers_views_and_middleware_alike()
    {
        // ADR 0232: Bonobo's culture, written by two controllers and read by the AcquireRequestState middleware (ADR 0231).
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n",
            ["Program.cs"] = SessionSetUp,
            ["Controllers/HomeController.cs"] = "using System.Globalization;\nnamespace App.Controllers\n{\npublic class HomeController : Controller\n{\n"
                                               + "    public void Pick(string lang) { Session[\"Culture\"] = new CultureInfo(lang); }\n"
                                               + "    public void Save(string lang) { this.Session[\"Culture\"] = new CultureInfo(lang); Session.Remove(\"Other\"); }\n}\n}\n",
            ["Global.asax.cs"] = "using System.Globalization;\nnamespace App\n{\npublic static class MvcApplication\n{\n"
                                 + "    private static void OnAcquireRequestState(HttpContext context)\n    {\n"
                                 + "        var culture = (CultureInfo)context.Session[\"Culture\"];\n"
                                 + "        if (culture == null) { context.Session[\"Culture\"] = culture = new CultureInfo(\"en\"); }\n"
                                 + "        CultureInfo.CurrentUICulture = culture;\n    }\n}\n}\n",
            ["Views/Home/Index.cshtml"] = "<p>@Session[\"Culture\"]</p>\n",
        };

        var changes = _codemod.Apply(new ProjectSnapshot("App.csproj", files));

        var home = changes.Files["Controllers/HomeController.cs"].ShouldNotBeNull();
        home.ShouldContain("public void Pick(string lang) { SessionObjects.Set(HttpContext, \"Culture\", new CultureInfo(lang)); }");
        home.ShouldContain("public void Save(string lang) { SessionObjects.Set(HttpContext, \"Culture\", new CultureInfo(lang)); HttpContext.Session.Remove(\"Other\"); }");
        home.ShouldNotContain("using App;"); // App.Controllers sees App's types
        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("var culture = (CultureInfo)SessionObjects.Get(context, \"Culture\");");
        global.ShouldNotContain("using App;");
        changes.Files["Views/Home/Index.cshtml"].ShouldBe("<p>@(global::App.SessionObjects.Get(Context, \"Culture\"))</p>\n");
    }

    [Fact]
    public void Types_a_key_from_its_reads_through_CurrentHttpContext_and_const_keys()
    {
        // ADR 0122: the store's type is unknown (an entity's property), but every read says `as string`; static code
        // reaches the session through CurrentHttpContext or a local set from it, with keys in const fields.
        const string notice = """
            public static class Notice
            {
                private const string Key = "Notice.Text";

                public static string Take()
                {
                    var session = CurrentHttpContext.Value != null ? CurrentHttpContext.Value.Session : null;
                    var text = session != null ? session[Key] as string : null;
                    session?.Remove(Key);
                    return text ?? (CurrentHttpContext.Value.Session["Skipper"] as string);
                }

                public static void Set(string text)
                {
                    CurrentHttpContext.Value.Session[Key] = text;
                }
            }

            """;
        var project = Project("    public void P(Berth b) { Session[\"Skipper\"] = b.Skipper; }");
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal) { ["Infrastructure/Notice.cs"] = notice };

        var changes = _codemod.Apply(new ProjectSnapshot("App.csproj", files));

        changes.Notes.ShouldBeEmpty();
        changes.Files["Controllers/HomeController.cs"].ShouldNotBeNull().ShouldContain("HttpContext.Session.SetString(\"Skipper\", b.Skipper);");
        changes.Files["Infrastructure/Notice.cs"].ShouldBe("""
            using Microsoft.AspNetCore.Http;

            public static class Notice
            {
                private const string Key = "Notice.Text";

                public static string Take()
                {
                    var session = CurrentHttpContext.Value != null ? CurrentHttpContext.Value.Session : null;
                    var text = session != null ? session.GetString(Key) : null;
                    session?.Remove(Key);
                    return text ?? (CurrentHttpContext.Value.Session.GetString("Skipper"));
                }

                public static void Set(string text)
                {
                    CurrentHttpContext.Value.Session.SetString(Key, text);
                }
            }

            """);
        _codemod.Apply(new ProjectSnapshot("App.csproj", Applied(files, changes))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_view_read_of_a_key_stored_as_JSON()
    {
        var changes = _codemod.Apply(Project(
            "    public void P(List<string> rooms) { Session[\"Rooms\"] = rooms; } public object Q() => Session[\"Rooms\"] as List<string>;",
            "<p>@Session[\"Rooms\"]</p>\n"));

        changes.Files["Controllers/HomeController.cs"].ShouldNotBeNull().ShouldContain(
            "JsonSerializer.Deserialize<List<string>>(HttpContext.Session.GetString(\"Rooms\") ?? \"null\")");
        changes.Files.ShouldNotContainKey("Views/Home/Index.cshtml");
    }

    [Fact]
    public void Notes_a_key_that_is_not_a_literal()
    {
        var changes = _codemod.Apply(Project("    public object Q(string k) => Session[k];"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("its key is not a string literal");
    }

    [Theory]
    // Another object's Session, a controller with its own, a class that is not a controller, a static member.
    [InlineData("    public void P(Visit v) { v.Session[\"K\"] = 1; }")]
    [InlineData("    private Dictionary<string, object> Session = new(); public void P() { Session[\"K\"] = 1; }")]
    [InlineData("    public static void P() { Session[\"K\"] = 1; }")]
    public void Leaves_sessions_that_are_not_the_controller_s_own_alone(string body)
    {
        _codemod.Apply(Project(body)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_view_with_its_own_Session_alone()
    {
        var changes = _codemod.Apply(Project("    public void P() { Session[\"K\"] = 1; }", "@inject Harbor.Visit Session\n<p>@Session[\"K\"]</p>\n"));

        changes.Files.ShouldNotContainKey("Views/Home/Index.cshtml");
    }

    [Fact]
    public void Notes_a_project_without_session_set_up()
    {
        var changes = _codemod.Apply(Project("    public void P() { Session[\"K\"] = 1; }", program: "var app = builder.Build();\n"));

        changes.Files.ShouldContainKey("Controllers/HomeController.cs");
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("App.csproj: session is not set up");
    }

    [Fact]
    public async Task The_store_keeps_an_object_across_requests_of_one_session_and_Remove_and_Clear_reach_it()
    {
        // ADR 0232: compile the store as the codemod writes it and run it over ASP.NET Core's own session.
        var changes = _codemod.Apply(Project("    public void P(Berth b) { Session[\"K\"] = b; }"));
        var code = changes.Files["SessionObjects.cs"].ShouldNotBeNull();
        _ = typeof(Microsoft.AspNetCore.Builder.SessionOptions).Assembly; // loaded, so it is among the references
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && a.Location.Length > 0)
            .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "SessionObjects", [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)], references,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var store = System.Reflection.Assembly.Load(stream.ToArray()).GetType("App.SessionObjects")!;
        object? Get(Microsoft.AspNetCore.Http.HttpContext context, string key) => store.GetMethod("Get")!.Invoke(null, [context, key]);
        void Set(Microsoft.AspNetCore.Http.HttpContext context, string key, object? value) => store.GetMethod("Set")!.Invoke(null, [context, key, value]);

        var cache = new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(
            Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions()));
        var services = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        Microsoft.AspNetCore.Http.HttpContext Request(string sessionKey, bool isNew)
        {
            var session = new Microsoft.AspNetCore.Session.DistributedSession(cache, sessionKey, TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(1),
                () => true, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, isNew);
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
            context.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new Microsoft.AspNetCore.Session.SessionFeature { Session = session });
            return context;
        }

        var culture = new System.Globalization.CultureInfo("de-CH");
        var first = Request("key-1", isNew: true);
        Get(first, "Culture").ShouldBeNull();
        Set(first, "Culture", culture);
        first.Session.Keys.ShouldContain("Culture"); // establishes the session: its cookie goes out, its id stays
        await first.Session.CommitAsync(TestContext.Current.CancellationToken);

        var second = Request("key-1", isNew: false);
        Get(second, "Culture").ShouldBeSameAs(culture);
        Get(Request("key-2", isNew: true), "Culture").ShouldBeNull(); // another session
        second.Session.Remove("Culture");
        Get(second, "Culture").ShouldBeNull();
        Set(second, "Culture", culture);
        second.Session.Clear();
        Get(second, "Culture").ShouldBeNull();
    }
}
