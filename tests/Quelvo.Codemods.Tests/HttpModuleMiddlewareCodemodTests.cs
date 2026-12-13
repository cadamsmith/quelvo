using System.Text.RegularExpressions;

namespace Quelvo.Codemods.Tests;

public class HttpModuleMiddlewareCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpModuleMiddleware");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";

    private readonly HttpModuleMiddlewareCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

    private static string Module(string init, string handlers, string dispose = "") =>
        "using System;\nusing System.Web;\npublic class M : IHttpModule\n{\n    public void Init(HttpApplication app)\n    {\n" + init
        + "    }\n\n    public void Dispose()\n    {\n" + dispose + "    }\n\n" + handlers + "}\n";

    private const string Begin = "    private void OnBegin(object sender, EventArgs e)\n    {\n        var c = ((HttpApplication)sender).Context;\n        c.Response.StatusCode = 404;\n    }\n";

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        changes.Files.Keys.ShouldBe(["GateModule.cs"]);
        changes.Files["GateModule.cs"].ShouldBe(Folder("after")["GateModule.cs"]);
        changes.Notes.ShouldHaveSingleItem().ShouldContain("app.UseMiddleware<Quay.Portal.GateModule>();");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = new Dictionary<string, string>(before) { ["GateModule.cs"] = _codemod.Apply(new ProjectSnapshot(ProjectFile, before)).Files["GateModule.cs"]! };

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("        app.BeginRequest += (s, e) => { };\n", "", "", "Init does more")]
    [InlineData("        app.LogRequest += OnBegin;\n", Begin, "", "LogRequest")]
    [InlineData("        app.BeginRequest += OnBegin;\n", Begin, "        Console.WriteLine();\n", "Dispose does work")]
    [InlineData("        app.BeginRequest += OnBegin;\n",
        "    private void OnBegin(object sender, EventArgs e)\n    {\n        var a = (HttpApplication)sender;\n    }\n", "", "sender or event arguments")]
    [InlineData("        app.Error += OnBegin;\n",
        "    private void OnBegin(object sender, EventArgs e)\n    {\n        var c = ((HttpApplication)sender).Context;\n        c.Server.ClearError();\n    }\n", "", "ClearError")]
    [InlineData("        app.BeginRequest += OnBegin;\n", "    public M() { }\n\n" + Begin, "", "instance constructor")]
    public void Leaves_modules_it_cannot_map_with_a_note(string init, string handlers, string dispose, string reason)
    {
        var changes = _codemod.Apply(Project(Module(init, handlers, dispose)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    public void Leaves_projects_that_are_not_libraries_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project(Module("        app.BeginRequest += OnBegin;\n", Begin), projectText)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Converts_a_module_with_a_static_constructor_and_keeps_it()
    {
        // ADR 0172: BlogEngine's Security and SmartStore's SmartUrlRoutingModule set static state once, as before.
        const string ctor = "    private static readonly string Name;\n\n    static M()\n    {\n        Name = \"m\";\n    }\n\n";
        var changes = _codemod.Apply(Project(Module("        app.BeginRequest += OnBegin;\n", ctor + Begin)));

        var code = changes.Files["Code.cs"].ShouldNotBeNull();
        code.ShouldContain("static M()\n    {\n        Name = \"m\";\n    }");
        code.ShouldContain("public async Task InvokeAsync(HttpContext context)");
        code.ShouldNotContain("IHttpModule");
        changes.Notes.ShouldNotContain(n => n.Contains("left as an IHttpModule", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_code_that_only_mentions_IHttpModule()
    {
        _codemod.Apply(Project("// IHttpModule was here\npublic class C { }\n")).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Keeps_regions_around_Init_and_Dispose_balanced_and_drops_their_comments()
    {
        var code = "using System;\nusing System.Web;\npublic class M : IHttpModule\n{\n"
                   + "    #region Fields\n\n    private int count;\n\n    #endregion\n\n    #region IHttpModule\n\n"
                   + "    /// <summary>Disposes of the module.</summary>\n    public void Dispose()\n    {\n    }\n\n"
                   + "    /// <summary>Initializes a module and prepares it to handle requests.</summary>\n"
                   + "    public void Init(HttpApplication app)\n    {\n        app.BeginRequest += OnBegin;\n    }\n\n    #endregion\n\n"
                   + Begin + "}\n";

        var changes = _codemod.Apply(Project(code));

        var rewritten = changes.Files["Code.cs"].ShouldNotBeNull();
        Regex.Matches(rewritten, @"#region\b").Count.ShouldBe(2);
        Regex.Matches(rewritten, @"#endregion\b").Count.ShouldBe(2);
        rewritten.ShouldContain("    #region IHttpModule\n");
        rewritten.ShouldNotContain("Initializes a module");
        rewritten.ShouldNotContain("Disposes of the module");
        rewritten.ShouldContain("public async Task InvokeAsync(HttpContext context)");
    }
}
