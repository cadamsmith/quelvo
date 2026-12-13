namespace Quelvo.Codemods.Tests;

public class HttpHandlerEndpointCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HttpHandlerEndpoint");
    private const string ProjectFile = "Orchard.Web.csproj";

    private readonly HttpHandlerEndpointCodemod _codemod = new();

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

        // The duplicate in system.web maps once; the wildcard and the verb list are notes; StaticFileHandler is not ours.
        changes.Notes.Count.ShouldBe(3);
        changes.Notes[0].ShouldStartWith("Handlers/PlotFeed.cs: PlotFeed is an endpoint class now");
        changes.Notes[1].ShouldStartWith("Web.config: *.plot.axd was handled by Orchard.Web.Handlers.PlotFeed");
        changes.Notes[1].ShouldContain("wildcard");
        changes.Notes[2].ShouldStartWith("Web.config: upload.axd was handled by Orchard.Web.Handlers.PlotFeed");
        changes.Notes[2].ShouldContain("app.MapMethods");
    }

    [Fact]
    public void Is_idempotent_on_the_files()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Maps_a_handler_from_a_referenced_library_as_a_note_when_there_is_no_generated_Program()
    {
        var library = new ProjectSnapshot("Orchard.Core/Orchard.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Orchard.Core/Orchard.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Orchard.Core/Feed.cs"] = "using System.Web;\nnamespace Orchard.Core\n{\n    public class Feed : IHttpHandler\n    {\n        public bool IsReusable => true;\n\n        public void ProcessRequest(HttpContext context)\n        {\n        }\n    }\n}\n",
        });
        var web = new ProjectSnapshot("Orchard.Web/Orchard.Web.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Orchard.Web/Orchard.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Orchard.Web/Web.config"] = "<configuration><system.webServer><handlers><add name=\"Feed\" verb=\"*\" path=\"feed.axd\" type=\"Orchard.Core.Feed, Orchard.Core\" /></handlers></system.webServer></configuration>",
        }) { References = [library] };

        var changes = _codemod.Apply(web);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldBe(
            "Orchard.Web/Web.config: feed.axd was handled by Orchard.Core.Feed: app.Map(\"/feed.axd\", context => new Orchard.Core.Feed().ProcessRequestAsync(context)); (add it to Program.cs before app.Run(), ADR 0164).");
    }

    [Theory]
    [InlineData("public abstract class H : IHttpHandler { public bool IsReusable => true; public abstract void ProcessRequest(HttpContext context); }")]
    [InlineData("public class H : IHttpHandler { public bool IsReusable => true; void IHttpHandler.ProcessRequest(HttpContext context) { } }")]
    [InlineData("public class H : IHttpHandler { public bool IsReusable => true; public virtual void ProcessRequest(HttpContext context) { } }")]
    [InlineData("public class H : IHttpAsyncHandler { public bool IsReusable => true; public void ProcessRequest(HttpContext context) { } }")]
    public void Leaves_handlers_it_cannot_convert_alone(string type)
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["H.cs"] = "using System.Web;\n" + type + "\n",
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
