namespace Quelvo.Codemods.Tests;

public class WebApi2ControllerCodemodTests
{
    private const string ProjectFile = "Kennel.Web.csproj";

    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "WebApi2Controllers");

    private const string WebApiConfig = """
        using System.Web.Http;
        public static class WebApiConfig
        {
            public static void Register(HttpConfiguration config) =>
                config.Routes.MapHttpRoute("DefaultApi", "api/{controller}/{id}", new { id = RouteParameter.Optional });
        }
        """;

    private readonly WebApi2ControllerCodemod _codemod = new();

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

    private const string WebApiUsing = "using System.Web.Http;\n";

    /// <summary>A project with <paramref name="controller"/> in Controllers/C.cs, given <c>using System.Web.Http;</c> unless it has usings.</summary>
    private static ProjectSnapshot Project(string controller, string? config = WebApiConfig, params (string Path, string Text)[] others)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Controllers/C.cs"] = controller.Contains("using ", StringComparison.Ordinal) ? controller : WebApiUsing + controller,
        };
        if (config is not null)
        {
            files["App_Start/WebApiConfig.cs"] = config;
        }

        foreach (var (path, text) in others)
        {
            files[path] = text;
        }

        return new ProjectSnapshot(ProjectFile, files);
    }

    private string Rewrite(string controller, string? config = WebApiConfig, params (string, string)[] others) =>
        Controller(Project(controller, config, others), out _);

    /// <summary>Controllers/C.cs after the codemod, without the using the test helper added (now the ASP.NET Core one).</summary>
    private string Controller(ProjectSnapshot project, out ProjectChanges changes)
    {
        changes = _codemod.Apply(project);
        var text = Applied(project.Files, changes)["Controllers/C.cs"];
        const string Rewritten = "using Microsoft.AspNetCore.Mvc;\n";
        return text.StartsWith(Rewritten, StringComparison.Ordinal) && !project.Files["Controllers/C.cs"].StartsWith("using Microsoft", StringComparison.Ordinal)
            ? text[Rewritten.Length..]
            : text;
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

        changes.Files.Keys.Order().ShouldBe([
            "Controllers/Api/DogsController.cs", "Controllers/Api/KennelsController.cs", "Controllers/Api/VisitsController.cs"]);
        changes.Notes.Count.ShouldBe(3);
        changes.Notes[0].ShouldStartWith("Controllers/Api/DogsController.cs: line 66: DogsController.GetExport returns HttpResponseMessage");
        changes.Notes[1].ShouldStartWith("Controllers/Api/DogsController.cs: line 16: DogsController actions Get, GetBySize, GetExport all answer GET at the same route.");
        changes.Notes[2].ShouldStartWith("Controllers/Api/VisitsController.cs: line 21: VisitsController.GetLatest has no [Route]");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("{controller}/{id}", "[Route(\"[controller]\")]")]
    [InlineData("v2/api/{controller}/{id}", "[Route(\"v2/api/[controller]\")]")]
    public void Takes_the_class_route_from_the_projects_template(string template, string route)
    {
        var config = WebApiConfig.Replace("api/{controller}/{id}", template, StringComparison.Ordinal);

        var result = Rewrite("public class DogsController : ApiController { public string Get(int id) => null; }", config);

        result.ShouldBe($"{route}\npublic class DogsController : ControllerBase {{ [HttpGet(\"{{id}}\")] public string Get(int id) => null; }}");
    }

    [Theory]
    [InlineData(null, "no MapHttpRoute call")]
    [InlineData("api/{controller}/{id}/{format}", "is not prefix/{controller}, then {action} and {id} if any")]
    [InlineData("api/{controller}/{action}", "has defaults other than an optional id")]
    public void Adds_verbs_but_no_routes_when_the_template_is_not_usable(string? template, string reason)
    {
        var config = template is null ? null : WebApiConfig.Replace("api/{controller}/{id}", template, StringComparison.Ordinal);
        var project = Project("public class DogsController : ApiController { public string Get(int id) => null; }", config);

        Controller(project, out var changes)
            .ShouldBe("public class DogsController : ControllerBase { [HttpGet] public string Get(int id) => null; }");
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Theory]
    // A second template whose {id} is required, one that can match the URLs the first does, one with constraints.
    [InlineData("c.Routes.MapHttpRoute(\"Other\", \"other/{controller}/{id}\");", "has defaults other than an optional id")]
    [InlineData("c.Routes.MapHttpRoute(\"Other\", \"{controller}/{action}/{id}\", new { id = RouteParameter.Optional });", "can match the same URL")]
    [InlineData("c.Routes.MapHttpRoute(\"Other\", \"v2/{controller}/{id}\", new { id = RouteParameter.Optional }, new { id = @\"\\d+\" });", "has constraints or a handler")]
    public void Several_templates_are_usable_only_when_each_is_exact(string call, string reason)
    {
        var second = ("App_Start/More.cs", "class M { void R(dynamic c) { " + call + " } }");
        var project = Project("public class DogsController : ApiController { public void Delete(int id) { } }", WebApiConfig, second);

        var changes = _codemod.Apply(project);

        Applied(project.Files, changes)["Controllers/C.cs"].ShouldContain("[HttpDelete] public void Delete");
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    private const string AreaRoutes = """
        using System.Web.Http;
        public class V1AreaRegistration
        {
            public void RegisterArea(dynamic context) =>
                context.Routes.MapHttpRoute("V1", "api/v1/{controller}/{action}/{id}", new { id = RouteParameter.Optional });
        }
        """;

    [Fact]
    public void Puts_every_template_that_reached_an_action_on_it()
    {
        // ADR 0114: Web API chose controllers by name alone, so each answered on every template.
        var result = Rewrite("""
            public class DogsController : ApiController
            {
                [HttpGet]
                public string Next() => null;

                public string GetById(int id) => null;

                [HttpGet, HttpHead]
                public string Peek(int? id, int size) => null;

                [AcceptVerbs("GET")]
                public string Find(string name) => null;
            }
            """, WebApiConfig, ("Areas/V1/V1AreaRegistration.cs", AreaRoutes));

        result.ShouldBe("""
            public class DogsController : ControllerBase
            {
                [HttpGet("api/[controller]")]
                [HttpGet("api/v1/[controller]/[action]")]
                public string Next() => null;

                [HttpGet("api/[controller]/{id}")]
                [HttpGet("api/v1/[controller]/[action]/{id}")]
                public string GetById(int id) => null;

                [HttpGet("api/[controller]/{id?}"), HttpGet("api/v1/[controller]/[action]/{id?}"), HttpHead("api/[controller]/{id?}"), HttpHead("api/v1/[controller]/[action]/{id?}")]
                public string Peek(int? id, int size) => null;

                [AcceptVerbs("GET", Route = "api/[controller]")]
                [AcceptVerbs("GET", Route = "api/v1/[controller]/[action]")]
                public string Find(string name) => null;
            }
            """);
    }

    [Fact]
    public void Gives_no_route_from_a_template_where_Web_API_could_never_choose()
    {
        var project = Project("""
            public class DogsController : ApiController
            {
                [HttpGet]
                public string Next() => null;

                [HttpGet]
                public string Last() => null;
            }
            """, WebApiConfig, ("Areas/V1/V1AreaRegistration.cs", AreaRoutes));

        var result = Controller(project, out var changes);

        result.ShouldBe("""
            public class DogsController : ControllerBase
            {
                [HttpGet("api/v1/[controller]/[action]")]
                public string Next() => null;

                [HttpGet("api/v1/[controller]/[action]")]
                public string Last() => null;
            }
            """);
        changes.Notes.ShouldHaveSingleItem().ShouldBe("Controllers/C.cs: line 2: DogsController actions Next, Last answered \"api/{controller}/{id}\" only "
                                                      + "with Web API's \"multiple actions\" error, since each shares its verb and URL parameters with another: "
                                                      + "they get no route from that template.");
        _codemod.Apply(new ProjectSnapshot(ProjectFile, Applied(project.Files, changes))).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("public string Get(string id = null) => id;", "[HttpGet(\"{id?}\")] public string Get(string id = null) => id;")]
    [InlineData("public string Find(Guid ID) => null;", "[HttpPost(\"{ID}\")] public string Find(Guid ID) => null;")]
    [InlineData("public void Patch([FromBody] int id) { }", "[HttpPatch] public void Patch([FromBody] int id) { }")]
    [InlineData("[HttpPut, HttpPost] public void Save(int id) { }", "[HttpPut(\"{id}\"), HttpPost(\"{id}\")] public void Save(int id) { }")]
    [InlineData("[AcceptVerbs(\"GET\", \"HEAD\")] public void Peek(int id) { }", "[AcceptVerbs(\"GET\", \"HEAD\", Route = \"{id}\")] public void Peek(int id) { }")]
    [InlineData("public void Options() { }", "[HttpOptions] public void Options() { }")]
    [InlineData("protected void Get(int id) { }", "protected void Get(int id) { }")]
    [InlineData("public static void Get(int id) { }", "public static void Get(int id) { }")]
    [InlineData("public T Get<T>() => default;", "public T Get<T>() => default;")]
    public void Picks_the_verb_and_the_id_segment_as_Web_API_did(string action, string expected)
    {
        var result = Rewrite($"public class DogsController : ApiController {{ {action} }}");

        result.ShouldBe($"[Route(\"api/[controller]\")]\npublic class DogsController : ControllerBase {{ {expected} }}");
    }

    [Theory]
    [InlineData("public void Get() { } public void GetByName(string name) { }", "Get, GetByName all answer GET")]
    [InlineData("public void Post() { } public void Archive() { }", "Post, Archive all answer POST")]
    [InlineData("public void Get(int id) { } public void Find(string id) { } [HttpGet] public void Lookup(int ID) { }", "Get, Lookup all answer GET")]
    [InlineData("[AcceptVerbs(\"GET\", \"PUT\")] public void A() { } public void Put() { }", "A, Put all answer PUT")]
    public void Notes_actions_that_end_up_on_the_same_verb_and_route(string actions, string clash)
    {
        var changes = _codemod.Apply(Project($"public class DogsController : ApiController {{ {actions} }}"));

        changes.Notes.ShouldHaveSingleItem().ShouldContain(clash);
    }

    [Theory]
    [InlineData("public void Get() { } public void Get(int id) { }")]
    [InlineData("public void Get() { } public void Post() { }")]
    [InlineData("public void Get() { } [Route(\"api/dogs/all\")] public void GetAll() { }")]
    public void Does_not_note_actions_on_different_routes_or_verbs(string actions)
    {
        _codemod.Apply(Project($"public class DogsController : ApiController {{ {actions} }}")).Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Dog d", "[FromBody] Dog d", 0)]
    [InlineData("Size s", "Size s", 0)]
    [InlineData("int? n", "int? n", 0)]
    [InlineData("System.DateTime when", "System.DateTime when", 0)]
    [InlineData("Dog a, Dog b", "Dog a, Dog b", 1)]
    [InlineData("List<int> ids", "List<int> ids", 1)]
    [InlineData("Cat c", "Cat c", 1)]
    [InlineData("[FromUri] Dog d", "[FromQuery] Dog d", 0)]
    public void Reads_complex_types_from_the_body_as_Web_API_did(string parameters, string expected, int notes)
    {
        var models = ("Models.cs", "public class Dog { } public enum Size { S }");
        var project = Project($"public class DogsController : ApiController {{ public void Post({parameters}) {{ }} }}", WebApiConfig, models);

        var changes = _codemod.Apply(project);

        Applied(project.Files, changes)["Controllers/C.cs"].ShouldContain($"[HttpPost] public void Post({expected}) {{ }}");
        changes.Notes.Count.ShouldBe(notes);
    }

    [Theory]
    [InlineData("ResponseMessage(new HttpResponseMessage(HttpStatusCode.OK))", "Ok()")]
    [InlineData("ResponseMessage(new HttpResponseMessage(HttpStatusCode.Unauthorized))", "Unauthorized()")]
    [InlineData("ResponseMessage(new HttpResponseMessage(HttpStatusCode.Gone))", "StatusCode((int)HttpStatusCode.Gone)")]
    [InlineData("StatusCode(HttpStatusCode.NoContent)", "StatusCode((int)HttpStatusCode.NoContent)")]
    [InlineData("InternalServerError()", "StatusCode(500)")]
    [InlineData("InternalServerError(e)", "InternalServerError(e)")]
    [InlineData("StatusCode(204)", "StatusCode(204)")]
    public void Maps_results_that_mean_the_same(string before, string after)
    {
        var result = Rewrite($"public class DogsController : ApiController {{ public IHttpActionResult Get() => {before}; }}");

        result.ShouldContain($"public IActionResult Get() => {after};");
    }

    [Fact]
    public void Notes_a_response_message_it_cannot_map()
    {
        var project = Project("public class DogsController : ApiController { public IHttpActionResult Get() => ResponseMessage(Request.CreateResponse(HttpStatusCode.OK)); }");

        var changes = _codemod.Apply(project);

        changes.Notes.ShouldHaveSingleItem().ShouldContain("`ResponseMessage(...)` is left");
        Applied(project.Files, changes)["Controllers/C.cs"].ShouldContain("ResponseMessage(Request.CreateResponse(HttpStatusCode.OK))");
    }

    [Fact]
    public void Notes_a_controller_built_on_a_rewritten_one()
    {
        var other = ("Controllers/Puppies.cs", "public class PuppiesController : DogsController { public string GetAll() => null; }");
        var project = Project("public abstract class DogsController : ApiController { }", WebApiConfig, other);

        var changes = _codemod.Apply(project);

        changes.Files.Keys.ShouldBe(["Controllers/C.cs"]);
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Controllers/Puppies.cs: line 1: PuppiesController derives from DogsController");
    }

    [Fact]
    public void Qualified_base_and_existing_aspnetcore_using()
    {
        var result = Rewrite("""
            using Microsoft.AspNetCore.Mvc;
            using System.Web.Http;

            public class DogsController : System.Web.Http.ApiController
            {
            }
            """);

        result.ShouldBe("""
            using Microsoft.AspNetCore.Mvc;

            [Route("api/[controller]")]
            public class DogsController : ControllerBase
            {
            }
            """);
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var result = Rewrite("public class DogsController : ApiController\r\n{\r\n    public void Delete(int id) { }\r\n}\r\n");

        result.ShouldBe("[Route(\"api/[controller]\")]\r\npublic class DogsController : ControllerBase\r\n{\r\n    [HttpDelete(\"{id}\")]\r\n    public void Delete(int id) { }\r\n}\r\n");
    }

    [Fact]
    public void Leaves_a_projects_own_ApiController_class_alone()
    {
        var own = ("Controllers/ApiController.cs", "using System.Web.Mvc; public abstract class ApiController : Controller { }");
        var project = Project("using System.Web.Http;\npublic class PackagesController : ApiController { public string Get() => null; }", WebApiConfig, own);

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("public class HomeController : Controller { public string Index() => null; }")]
    [InlineData("using System.Web.Mvc;\npublic class PackagesController : ApiController { public string Get() => null; }")]
    [InlineData("public class PackagesController : Other.ApiController { public string Get() => null; }")]
    [InlineData("// An ApiController used to live here.\npublic class Notes { }")]
    [InlineData("public class DogsController : ControllerBase { public string Get(int id) => null; }")]
    public void Leaves_other_code_alone(string code)
    {
        _codemod.Apply(Project(code)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_projects_without_ApiController_alone()
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string> { [ProjectFile] = "<Project />", ["Views/Api.cshtml"] = "ApiController" });

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    private const string WebApiFilter = """
        using System.Net;
        using System.Net.Http;
        using System.Web.Http.Filters;

        namespace Kennel.Infrastructure
        {
            public class ApiErrors : ExceptionFilterAttribute
            {
                public override void OnException(HttpActionExecutedContext context)
                {
                    Log(context.ActionContext.ActionDescriptor.ActionName, context.Exception);
                    if (context.Exception is TimeoutException)
                    {
                        context.Response = context.Request.CreateResponse(HttpStatusCode.ServiceUnavailable, "Try again.");
                    }
                    else if (context.Exception is NotSupportedException)
                    {
                        context.Response = context.Request.CreateResponse((HttpStatusCode)418);
                    }
                }

                private static void Log(string action, Exception error) { }
            }
        }
        """;

    [Fact]
    public void Turns_a_Web_API_exception_filter_into_an_MVC_one()
    {
        // ADR 0115.
        var project = Project("public class DogsController : ApiController { }", WebApiConfig, ("Infrastructure/ApiErrors.cs", WebApiFilter));

        var changes = _codemod.Apply(project);

        changes.Files["Infrastructure/ApiErrors.cs"].ShouldBe(WebApiFilter
            .Replace("using System.Web.Http.Filters;", "using Microsoft.AspNetCore.Mvc.Filters;\nusing Microsoft.AspNetCore.Mvc;", StringComparison.Ordinal)
            .Replace("HttpActionExecutedContext", "ExceptionContext", StringComparison.Ordinal)
            .Replace("context.ActionContext.ActionDescriptor.ActionName", "context.ActionDescriptor.RouteValues[\"action\"]", StringComparison.Ordinal)
            .Replace("context.Response = context.Request.CreateResponse(HttpStatusCode.ServiceUnavailable, \"Try again.\")",
                "context.Result = new ObjectResult(\"Try again.\") { StatusCode = (int)HttpStatusCode.ServiceUnavailable }", StringComparison.Ordinal)
            .Replace("context.Response = context.Request.CreateResponse((HttpStatusCode)418)",
                "context.Result = new StatusCodeResult((int)((HttpStatusCode)418))", StringComparison.Ordinal));
        changes.Notes.ShouldBeEmpty();

        var again = new ProjectSnapshot(ProjectFile, Applied(project.Files, changes));
        _codemod.Apply(again).Files.ShouldNotContainKey("Infrastructure/ApiErrors.cs");
    }

    [Theory]
    [InlineData("Log(context.ActionContext.ActionDescriptor.ActionName, context.Exception);", "Log(context.ActionContext.Request.RequestUri.ToString(), context.Exception);", "reads `context.ActionContext.Request.RequestUri.ToString`")]
    [InlineData("public override void OnException(HttpActionExecutedContext context)", "public override System.Threading.Tasks.Task OnExceptionAsync(HttpActionExecutedContext context, System.Threading.CancellationToken token)", "overrides more than OnException")]
    public void Leaves_an_exception_filter_it_cannot_carry_over(string from, string to, string why)
    {
        var project = Project("public class DogsController : ApiController { }", WebApiConfig, ("Infrastructure/ApiErrors.cs", WebApiFilter.Replace(from, to, StringComparison.Ordinal)));

        var changes = _codemod.Apply(project);

        changes.Files.ShouldNotContainKey("Infrastructure/ApiErrors.cs");
        changes.Notes.ShouldContain(n => n.StartsWith("Infrastructure/ApiErrors.cs: line 7: ApiErrors is a Web API exception filter and is left", StringComparison.Ordinal)
                                         && n.Contains(why, StringComparison.Ordinal));
    }
}
