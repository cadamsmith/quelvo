namespace Quelvo.Codemods.Tests;

public class RequestMembersCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RequestMembers");
    private const string ProjectFile = "Quay.Portal.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <FrameworkReference Include=\"Microsoft.AspNetCore.App\" />\n  </ItemGroup>\n</Project>\n";

    private readonly RequestMembersCodemod _codemod = new();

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
        var expected = Folder("after");
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(2);
        changes.Notes[0].ShouldStartWith("Gate.cs: line 21: UserHostAddress is now RemoteIpAddress?.ToString().");
        changes.Notes[1].ShouldStartWith("GateController.cs: line 10: GetBufferlessInputStream() is now Body.");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Theory]
    // ADR 0231: System.Web split Accept-Language at commas, skipped one space, kept the weights; null when missing or empty.
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("de-CH", new[] { "de-CH" })]
    [InlineData("fr-CH, fr;q=0.9,en;q=0.8", new[] { "fr-CH", "fr;q=0.9", "en;q=0.8" })]
    [InlineData("en,  de", new[] { "en", " de" })]
    public void Reads_user_languages_as_System_Web_split_them(string? header, string[]? expected)
    {
        var changes = _codemod.Apply(Project("using Microsoft.AspNetCore.Http;\npublic static class C { public static string[] P(HttpRequest r) => r.UserLanguages; }\n"));

        var code = changes.Files["Code.cs"].ShouldNotBeNull();
        code.ShouldContain("using System.Linq;");
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && a.Location.Length > 0)
            .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "UserLanguages", [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)], references,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var method = System.Reflection.Assembly.Load(stream.ToArray()).GetType("C")!.GetMethod("P")!;
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (header is not null)
        {
            context.Request.Headers.AcceptLanguage = header;
        }

        ((string[]?)method.Invoke(null, [context.Request])).ShouldBe(expected);
    }

    [Theory]
    // ADR 0118: UserAgent and HTTP_ server variables are header reads, null when missing as before.
    [InlineData("public string P(HttpRequest r) => r.UserAgent ?? \"\";", "public string P(HttpRequest r) => (string)r.Headers[\"User-Agent\"] ?? \"\";")]
    [InlineData("public int P(HttpRequest r) => r.UserAgent.Length;", "public int P(HttpRequest r) => ((string)r.Headers[\"User-Agent\"]).Length;")]
    [InlineData("public string P(HttpRequest r) { var f = r.ServerVariables[\"HTTP_X_FORWARDED_FOR\"]; return f; }",
                "public string P(HttpRequest r) { var f = (string)r.Headers[\"X-Forwarded-For\"]; return f; }")]
    [InlineData("public string[] P(HttpRequest r) => r.ServerVariables[\"HTTP_ACCEPT\"]?.Split(',');", "public string[] P(HttpRequest r) => ((string)r.Headers[\"Accept\"])?.Split(',');")]
    public void Reads_the_user_agent_and_HTTP_server_variables_as_headers(string member, string expected)
    {
        const string head = "using Microsoft.AspNetCore.Http;\npublic class C { ";
        var changes = _codemod.Apply(Project(head + member + " }\n"));

        var rewritten = changes.Files["Code.cs"].ShouldNotBeNull();
        rewritten.ShouldBe(head + expected + " }\n");
        _codemod.Apply(Project(rewritten)).Files.ShouldBeEmpty();
    }

    [Theory]
    // ADR 0209: other literal server variables read from a request.
    [InlineData("public string P(HttpRequest r) => r.ServerVariables[\"REMOTE_ADDR\"];", "public string P(HttpRequest r) => r.HttpContext.Connection.RemoteIpAddress?.ToString();")]
    [InlineData("public string P(HttpRequest r) => r.ServerVariables[\"LOCAL_ADDR\"];", "public string P(HttpRequest r) => r.HttpContext.Connection.LocalIpAddress?.ToString();")]
    [InlineData("public string P(HttpRequest r) => \"http://\" + r.ServerVariables[\"SERVER_NAME\"];", "public string P(HttpRequest r) => \"http://\" + r.Host.Host;")]
    [InlineData("public long P(HttpRequest r) => long.Parse(r.ServerVariables[\"SERVER_PORT\"]);",
                "public long P(HttpRequest r) => long.Parse(r.HttpContext.Connection.LocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture));")]
    [InlineData("public string P(HttpRequest r) => r.ServerVariables[\"HTTPS\"];", "public string P(HttpRequest r) => (r.IsHttps ? \"on\" : \"off\");")]
    [InlineData("public int P(HttpRequest r) => r.ServerVariables[\"AUTH_USER\"].Length;", "public int P(HttpRequest r) => (r.HttpContext.User.Identity?.Name ?? \"\").Length;")]
    public void Reads_other_literal_server_variables(string member, string expected)
    {
        const string head = "using Microsoft.AspNetCore.Http;\npublic class C { ";
        var changes = _codemod.Apply(Project(head + member + " }\n"));

        var rewritten = changes.Files["Code.cs"].ShouldNotBeNull();
        rewritten.ShouldBe(head + expected + " }\n");
        _codemod.Apply(Project(rewritten)).Files.ShouldBeEmpty();
    }

    [Theory]
    // Server variables that are not request headers, or whose name is not a literal.
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public string P(HttpRequest r) => r.ServerVariables[\"APP_POOL_ID\"]; }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public void P(HttpRequest r) { r.ServerVariables[\"REMOTE_ADDR\"] = \"\"; } }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public string P(Error e) => e.ServerVariables[\"REMOTE_ADDR\"]; }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public string P(HttpRequest r, string k) => r.ServerVariables[k]; }\n")]
    // A bare Request (whose, the syntax does not say), a local not from a request, another type's Url.
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public object P() => Request.Url; }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public object P(Uri link) { var request = link; return request.Url; } }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public object P(Link link) => link.Url; }\n")]
    // HttpContextBase (System.Web.Abstractions), and a mock setup's lambda parameter.
    [InlineData("public class C { public string P(HttpContextBase context) => context.Request.UserHostAddress; }\n")]
    [InlineData("public class C { public void P(Mock<HttpContextBase> m) => m.Setup(c => c.Request.Url).Returns((Uri)null); }\n")]
    // Reads not used as a string, and writes.
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public bool P(HttpRequest r) => r.Headers[\"A\"] == \"b\"; }\n")]
    [InlineData("using Microsoft.AspNetCore.Http;\npublic class C { public void P(HttpResponse r) { r.Headers[\"A\"] = \"b\"; } }\n")]
    public void Leaves_what_it_cannot_tell_is_a_System_Web_request_member(string code)
    {
        _codemod.Apply(Project(code)).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n")]
    public void Leaves_projects_not_on_the_shared_framework(string projectText)
    {
        _codemod.Apply(Project("public class C { public object P(HttpRequest r) => r.Url; }\n", projectText)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void In_a_web_project_rewrites_the_static_code_the_accessor_moved()
    {
        // ADR 0113: only files that read CurrentHttpContext.Value; the rest of a web project is other codemods'.
        const string code = "public static class H\n{\n    public static string Get(string n)\n    {\n        var v = CurrentHttpContext.Value.Request.Headers[n];\n        return v.Trim();\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));

        changes.Files["Code.cs"].ShouldBe(code.Replace("var v = CurrentHttpContext", "var v = (string)CurrentHttpContext", StringComparison.Ordinal));
    }

    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n";

    [Fact]
    public void In_a_web_project_rewrites_a_controllers_own_request()
    {
        const string code = "public class GateController : Controller\n{\n    public bool Open() => Request.IsAuthenticated && this.Request.IsLocal;\n"
                            + "    public Stream Body() => Request.GetBufferlessInputStream(disableMaxRequestLength: true);\n}\n";

        var changes = _codemod.Apply(Project(code, WebProject));

        changes.Files["Code.cs"].ShouldBe(
            "public class GateController : Controller\n{\n    public bool Open() => (Request.HttpContext.User.Identity?.IsAuthenticated == true) && "
            + "(this.Request.HttpContext.Connection.RemoteIpAddress is not null && (System.Net.IPAddress.IsLoopback(this.Request.HttpContext.Connection.RemoteIpAddress) "
            + "|| this.Request.HttpContext.Connection.RemoteIpAddress.Equals(this.Request.HttpContext.Connection.LocalIpAddress)));\n"
            + "    public Stream Body() => Request.Body;\n}\n");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("GetBufferlessInputStream() is now Body");
    }

    [Fact]
    public void Rewrites_the_request_of_an_MVC_filter_context()
    {
        const string code = "public class Gate : ActionFilterAttribute\n{\n    public override void OnActionExecuting(ActionExecutingContext filterContext)\n"
                            + "    {\n        var root = filterContext.HttpContext.Request.ApplicationPath;\n    }\n}\n";

        var changes = _codemod.Apply(Project(code, WebProject));

        changes.Files["Code.cs"].ShouldNotBeNull().ShouldContain("var root = (filterContext.HttpContext.Request.PathBase.HasValue ? filterContext.HttpContext.Request.PathBase.Value : \"/\");");
    }

    [Theory]
    // Web API 2's ApiController has an HttpRequestMessage; a local named Request is not the controller's.
    [InlineData("public class GateController : ApiController { public bool Open() => Request.IsLocal; }\n")]
    [InlineData("public class GateController : Controller { public bool Open(Thing Request) => Request.IsLocal; }\n")]
    [InlineData("public class Gate { public bool Open() => Request.IsLocal; }\n")]
    [InlineData("public class GateController : UmbracoApiController { public bool Open() => Request.IsLocal; }\n")]
    [InlineData("public class GateController : Controller { public bool Open(HttpRequestMessage m) => m.IsLocal(); }\n")]
    public void Leaves_a_Request_that_is_not_a_controllers(string code)
    {
        _codemod.Apply(Project(code, WebProject)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_controller_whose_project_base_is_a_Web_API_controller()
    {
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = WebProject,
            ["BaseApiController.cs"] = "public abstract class BaseApiController : ApiController { }\n",
            ["Code.cs"] = "public class GateController : BaseApiController { public bool Open() => Request.IsLocal() && Request.IsAuthenticated; }\n",
        });

        _codemod.Apply(project).Files.ShouldBeEmpty();
    }
}
