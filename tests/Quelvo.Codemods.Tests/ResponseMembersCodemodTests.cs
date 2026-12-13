namespace Quelvo.Codemods.Tests;

public class ResponseMembersCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ResponseMembers");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";
    private const string Usings = "using Microsoft.AspNetCore.Http;\n\n";

    private readonly ResponseMembersCodemod _codemod = new();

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

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(4);
        changes.Notes[0].ShouldStartWith("FeedEndpoint.cs: line 25: Response.Write is left");
        changes.Notes[1].ShouldStartWith("FeedEndpoint.cs: line 33: Response.OutputStream is now Body, passed on to code that may write to it synchronously: the request allows");
        changes.Notes[2].ShouldStartWith("FeedEndpoint.cs: line 38: Response.Write is left");
        changes.Notes[3].ShouldStartWith("GitController.cs: line 14: Response.AppendToLog is dropped");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Theory]
    // The innermost function decides: an async lambda in a sync method is async; a sync lambda in an async method isn't.
    [InlineData("public void P(HttpContext c) { Func<Task> f = async () => { c.Response.Write(\"a\"); }; }",
                "public void P(HttpContext c) { Func<Task> f = async () => { await c.Response.WriteAsync(\"a\"); }; }")]
    [InlineData("public async Task P(HttpContext c) { async Task W() { c.Response.Write(\"a\" + c.Request.Path); } await W(); }",
                "public async Task P(HttpContext c) { async Task W() { await c.Response.WriteAsync(\"a\" + c.Request.Path); } await W(); }")]
    [InlineData("public async Task P(HttpContext c, string s) { c.Response.Write(s); }",
                "public async Task P(HttpContext c, string s) { await c.Response.WriteAsync(s); }")]
    [InlineData("public async Task P(HttpContext c, int n) { c.Response.Write(n.ToString()); }",
                "public async Task P(HttpContext c, int n) { await c.Response.WriteAsync(n.ToString()); }")]
    [InlineData("public async Task P(HttpResponse r, byte[] b) { r.BinaryWrite(b); }",
                "public async Task P(HttpResponse r, byte[] b) { await r.Body.WriteAsync(b); }")]
    public void Awaits_writes_only_in_an_async_function(string code, string expected)
    {
        var changes = _codemod.Apply(Project($"public class C {{ {code} }}\n"));

        // WriteAsync(string) is an extension method in Microsoft.AspNetCore.Http; Body.WriteAsync is Stream's.
        var usings = expected.Contains(".Body.WriteAsync", StringComparison.Ordinal) ? "" : Usings;
        changes.Files["Code.cs"].ShouldBe($"{usings}public class C {{ {expected} }}\n");
    }

    [Theory]
    [InlineData("public async Task P(HttpContext c) { Action a = () => c.Response.Write(\"a\"); }")]
    [InlineData("public async Task P(HttpContext c) { Action a = () => { c.Response.Write(\"a\"); }; }")]
    [InlineData("public async Task P(HttpContext c, object o) { c.Response.Write(o); }")]
    [InlineData("public async Task P(HttpContext c) { lock (this) { c.Response.Write(\"a\"); } }")]
    [InlineData("public void P(HttpContext c) { c.Response.BinaryWrite(new byte[0]); }")]
    public void Leaves_writes_it_cannot_await_with_a_note(string code)
    {
        var changes = _codemod.Apply(Project($"public class C {{ {code} }}\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("ASP.NET Core refuses synchronous body writes");
    }

    [Theory]
    [InlineData("public class C { public void P(HttpContext c) { c.Response.End(); } }\n")]
    [InlineData("public class C { public void P(HttpContext c) { c.Response.Cache.SetNoStore(); } }\n")]
    [InlineData("public class C { public void P(HttpContext c) { c.Response.Redirect(\"/\"); } }\n")]
    // HttpContextBase and implicitly typed lambda parameters are not ASP.NET Core's (ADR 0097).
    [InlineData("public class C { public void P(HttpContextBase c) { c.Response.AppendHeader(\"a\", \"b\"); var s = c.Response.OutputStream; } }\n")]
    [InlineData("public class C { public void P(Mock<HttpContextBase> m) => m.Setup(c => c.Response.OutputStream).Returns((Stream)null); }\n")]
    // A header call with one argument, or a named one, is not System.Web's.
    [InlineData("public class C { public void P(HttpResponse r) { r.AppendHeader(\"a\"); } }\n")]
    public void Leaves_what_has_no_direct_equivalent_or_is_not_ASP_NET_Core(string code)
    {
        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Header_calls_and_the_output_stream_move_in_any_method()
    {
        const string code = "public class C\n{\n    public Stream P(HttpResponse r)\n    {\n        r.AddHeader(\"a\", \"b\");\n        return r.OutputStream;\n    }\n}\n";

        var changes = _codemod.Apply(Project(code));

        changes.Files["Code.cs"].ShouldBe(Usings + code.Replace("r.AddHeader", "r.Headers.Append", StringComparison.Ordinal)
            .Replace("r.OutputStream", "r.Body", StringComparison.Ordinal));
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Allows_synchronous_io_once_before_a_stream_handed_on()
    {
        // Bonobo's git result: a delegate that streams git's output into the response, twice in one method.
        const string code = "public class C\n{\n    public void P(HttpResponse response, Action<Stream> run)\n    {\n        run(response.OutputStream);\n        run(response.OutputStream);\n    }\n}\n";

        var changes = _codemod.Apply(Project(code));

        changes.Files["Code.cs"].ShouldBe("public class C\n{\n    public void P(HttpResponse response, Action<Stream> run)\n    {\n"
            + "        response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;\n"
            + "        run(response.Body);\n        run(response.Body);\n    }\n}\n");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("the request allows synchronous I/O, as IIS did (ADR 0234)");
    }

    [Fact]
    public void Notes_a_stream_handed_on_outside_a_block()
    {
        const string code = "public class C\n{\n    public XmlWriter P(HttpResponse r) => XmlWriter.Create(r.OutputStream);\n}\n";

        var changes = _codemod.Apply(Project(code));

        changes.Files["Code.cs"].ShouldNotBeNull().ShouldContain("=> XmlWriter.Create(r.Body);");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("throws at run time unless AllowSynchronousIO is on");
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    public void Leaves_projects_not_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project("public class C { public object P(HttpResponse r) => r.OutputStream; }\n", projectText)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void In_a_web_project_rewrites_a_controllers_response()
    {
        const string code = "public class GitController : Controller\n{\n    protected override void OnException(ExceptionContext filterContext)\n    {\n"
                            + "        filterContext.HttpContext.Response.Clear();\n        filterContext.HttpContext.Response.StatusDescription = \"Broken\";\n"
                            + "        filterContext.HttpContext.Response.TrySkipIisCustomErrors = true;\n        Response.BufferOutput = false;\n"
                            + "        Response.AppendToLog(\"FAILURE\");\n        Response.AddHeader(\"WWW-Authenticate\", \"Basic\");\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));

        changes.Files["Code.cs"].ShouldBe(Usings
            + "public class GitController : Controller\n{\n    protected override void OnException(ExceptionContext filterContext)\n    {\n"
            + "        filterContext.HttpContext.Response.Clear();\n"
            + "        filterContext.HttpContext.Response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>()!.ReasonPhrase = \"Broken\";\n"
            + "        Response.Headers.Append(\"WWW-Authenticate\", \"Basic\");\n    }\n}\n");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("AppendToLog is dropped");
    }
}
