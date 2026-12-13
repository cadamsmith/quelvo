namespace Quelvo.Codemods.Tests;

/// <summary>
/// ADR 0231: what <c>Application_Start</c> still does after routes and the rest move is a static method Program.cs calls,
/// and <c>Application_AcquireRequestState</c> and <c>Application_EndRequest</c> are middleware.
/// </summary>
public class GlobalAsaxStartAndStateTests
{
    private const string ProjectFile = "Harbor.Web.csproj";

    private readonly GlobalAsaxProgramCodemod _codemod = new();

    private const string Routes = """
        using System.Web.Mvc;
        using System.Web.Routing;

        namespace Harbor.Web
        {
            public class RouteConfig
            {
                public static void RegisterRoutes(RouteCollection routes)
                {
                    routes.MapRoute("Default", "{controller}/{action}", new { controller = "Home", action = "Index" });
                }
            }
        }

        """;

    private const string Support = """
        namespace Harbor.Web
        {
            public static class Seeds
            {
                public static void Initialize() { }

                public static void Check() { }
            }

            public static class Log
            {
                public static int Level { get; set; }

                public static void Write(string text) { }
            }
        }

        """;

    private static ProjectSnapshot Project(string global, string? webConfig = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Global.asax"] = "<%@ Application Inherits=\"Harbor.Web.MvcApplication\" %>",
            ["Global.asax.cs"] = global,
            ["App_Start/RouteConfig.cs"] = Routes,
            ["Support.cs"] = Support,
            ["Controllers/HomeController.cs"] = "public class HomeController : Controller { }\n",
        };
        if (webConfig is not null)
        {
            files["Web.config"] = webConfig;
        }

        return new ProjectSnapshot(ProjectFile, files);
    }

    private static string Global(string start, string members = "") => $$"""
        using System;
        using System.Security.Claims;
        using System.Web;
        using System.Web.Helpers;
        using System.Web.Routing;

        namespace Harbor.Web
        {
            public class MvcApplication : HttpApplication
            {
                protected void Application_Start()
                {
        {{start}}
                }
        {{members}}
            }
        }

        """;

    private const string Start = """
                    ConfigureLogging();
                    Log.Write("starting");

                    RouteConfig.RegisterRoutes(RouteTable.Routes);
                    Seeds.Initialize();

                    var mode = Environment.GetEnvironmentVariable("HARBOR_MODE");
                    if (mode == "strict")
                    {
                        Seeds.Check();
                    }

                    try
                    {
                        AntiForgeryConfig.UniqueClaimTypeIdentifier = ClaimTypes.NameIdentifier;
                        Log.Write("checked");
                    }
                    catch (Exception ex)
                    {
                        Log.Write(ex.Message);
                        throw;
                    }
        """;

    private const string ConfigureLogging = """

                private void ConfigureLogging()
                {
                    Log.Level = 2;
                }
        """;

    [Fact]
    public void Keeps_what_Application_Start_still_does_in_order_in_a_static_method_Program_calls()
    {
        var changes = _codemod.Apply(Project(Global(Start, ConfigureLogging)));

        changes.Files["Global.asax.cs"].ShouldBe("""
            using System;
            using System.Security.Claims;
            using System.Web;

            namespace Harbor.Web
            {
                public static class MvcApplication
                {
                    // Was Application_Start: Program.cs calls it once the app is built, after what moved there (ADR 0231).
                    internal static void Application_Start()
                    {
                        ConfigureLogging();
                        Log.Write("starting");

                        Seeds.Initialize();

                        var mode = Environment.GetEnvironmentVariable("HARBOR_MODE");
                        if (mode == "strict")
                        {
                            Seeds.Check();
                        }

                        try
                        {
                            Log.Write("checked");
                        }
                        catch (Exception ex)
                        {
                            Log.Write(ex.Message);
                            throw;
                        }
                    }

                    private static void ConfigureLogging()
                    {
                        Log.Level = 2;
                    }
                }
            }

            """);
        changes.Files["Global.asax"].ShouldBeNull();
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("// The rest of Application_Start, once the app is built (ADR 0178, ADR 0231).\nMvcApplication.Application_Start();\n");
        program.IndexOf("MvcApplication.Application_Start();", StringComparison.Ordinal)
            .ShouldBeGreaterThan(program.IndexOf("var app = builder.Build();", StringComparison.Ordinal));
        program.ShouldNotContain("Seeds.Initialize();");
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: line 27: `AntiForgeryConfig.UniqueClaimTypeIdentifier = ClaimTypes.NameIdentifier;` is dropped", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: Application_Start still does `ConfigureLogging();`, `Log.Write(\"starting\");`, "
                                                      + "`var mode = Environment.GetEnvironmentVariable(\"HARBOR_MODE\");`, `if (mode == \"strict\")`, `try`: it is a static method now", StringComparison.Ordinal));
        changes.Notes.ShouldNotContain(n => n.Contains("still holds", StringComparison.Ordinal));
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = Project(Global(Start, ConfigureLogging));
        var changes = _codemod.Apply(project);
        var once = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            if (text is null)
            {
                once.Remove(path);
            }
            else
            {
                once[path] = text;
            }
        }

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("            Log.Write(this.ToString());\n", "uses this")]
    [InlineData("            Log.Write(HttpContext.Current.Request.Path);\n", "reads HttpContext.Current, which has no request at startup")]
    [InlineData("            Log.Write(Server.MachineName);\n", "uses Server, an HttpApplication member")]
    [InlineData("            if (Log.Level == 0) { return; }\n            Log.Write(\"on\");\n", "returns early")]
    [InlineData("            Log.Write(Name);\n", "uses Name, an instance member")]
    [InlineData("            GlobalFilters.Filters.Add(new HandleErrorAttribute());\n            Log.Write(\"on\");\n", "sets up MVC through GlobalFilters")]
    public void Leaves_Application_Start_whole_when_what_is_left_needs_the_application(string start, string why)
    {
        var changes = _codemod.Apply(Project(Global(start, "\n        public string Name { get; set; }\n")));

        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: what Application_Start still does stays in it", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs still holds", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcApplication.Application_Start");
    }

    [Fact]
    public void Leaves_Application_Start_whole_when_a_kept_statement_reads_a_local_a_moved_one_declared()
    {
        var changes = _codemod.Apply(Project(Global("""
                        var routes = RouteTable.Routes;
                        RouteConfig.RegisterRoutes(routes);
                        Log.Write(routes.Count.ToString());
            """)));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcApplication.Application_Start");
    }

    private const string SessionConfig = "<configuration><system.web><sessionState mode=\"InProc\" /></system.web></configuration>";

    private const string Culture = """

                protected void Application_AcquireRequestState(object sender, EventArgs e)
                {
                    if (HttpContext.Current.Session == null)
                    {
                        return;
                    }

                    var language = "en";
                    if (Request.UserLanguages != null && Request.UserLanguages.Length != 0)
                    {
                        language = Request.UserLanguages[0];
                    }

                    Session["Language"] = language;
                }
        """;

    [Fact]
    public void Makes_AcquireRequestState_middleware_after_session_with_its_body_a_method_of_the_request()
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");", Culture), SessionConfig));

        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("""
                    // Was Application_AcquireRequestState: runs for every request, once its session is there (ADR 0231).
                    public static async Task Application_AcquireRequestState(HttpContext context, RequestDelegate next)
                    {
                        if (HasSession(context))
                        {
                            await context.Session.LoadAsync();
                        }

                        OnAcquireRequestState(context);
                        await next(context);
                    }

                    private static void OnAcquireRequestState(HttpContext context)
                    {
                        if (!HasSession(context))
                        {
                            return;
                        }

                        var language = "en";
                        if ((string.IsNullOrEmpty(context.Request.Headers.AcceptLanguage) ? null : ((string)context.Request.Headers.AcceptLanguage)!.Split(',').Select(userLanguage => userLanguage.StartsWith(' ') ? userLanguage[1..] : userLanguage).ToArray()) != null
            """);
        global.ShouldContain("        context.Session[\"Language\"] = language;\n");
        global.ShouldContain("""
                    // System.Web gave a session to the handlers that asked for one: here, MVC controllers' actions (ADR 0080, ADR 0231).
                    private static bool HasSession(HttpContext context) =>
                        context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                        && typeof(Controller).IsAssignableFrom(action.ControllerTypeInfo);
            """);
        foreach (var used in new[] { "System.Linq", "System.Threading.Tasks", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Controllers" })
        {
            global.ShouldContain($"using {used};\n");
        }

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("app.UseSession();\napp.Use(MvcApplication.Application_AcquireRequestState);\n");
        program.ShouldContain("MvcApplication.Application_Start();\n");
    }

    [Fact]
    public void Leaves_AcquireRequestState_that_reads_session_when_the_app_has_none_set_up()
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");", Culture),
            "<configuration><system.web><sessionState mode=\"StateServer\" /></system.web></configuration>"));

        changes.Notes.ShouldContain(n => n.Contains("Application_AcquireRequestState: the app's session is not set up in Program.cs", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Application_AcquireRequestState");
    }

    [Fact]
    public void Makes_EndRequest_middleware_that_runs_after_the_rest_failed_requests_too()
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");", """

                    protected void Application_EndRequest()
                    {
                        Log.Write(Context.Request.Path);
                    }
            """)));

        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("""
                    // Was Application_EndRequest: runs after the rest of every request, failed ones too (ADR 0231).
                    public static async Task Application_EndRequest(HttpContext context, RequestDelegate next)
                    {
                        try
                        {
                            await next(context);
                        }
                        finally
                        {
                            OnEndRequest(context);
                        }
                    }

                    private static void OnEndRequest(HttpContext context)
                    {
                        Log.Write(context.Request.Path);
                    }
            """);
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.IndexOf("app.Use(MvcApplication.Application_EndRequest);", StringComparison.Ordinal)
            .ShouldBeLessThan(program.IndexOf("app.UseRouting();", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Response.Write(\"done\");")]
    [InlineData("HttpContext.Current.Response.Headers.Add(\"X-Done\", \"1\");")]
    public void Leaves_EndRequest_that_writes_the_response(string statement)
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");",
            $"\n        protected void Application_EndRequest()\n        {{\n            {statement}\n        }}\n")));

        changes.Notes.ShouldContain(n => n.Contains("Application_EndRequest: line", StringComparison.Ordinal)
                                         && (n.Contains("the response", StringComparison.Ordinal) || n.Contains("Response, an HttpApplication member", StringComparison.Ordinal)));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Application_EndRequest");
    }

    private const string ErrorPage = """

                protected void Application_Error(object sender, EventArgs e)
                {
                    Exception exception = Server.GetLastError();
                    if (exception != null)
                    {
                        Response.Clear();
                        HttpException httpException = exception as HttpException;

                        RouteData routeData = new RouteData();
                        routeData.Values.Add("controller", "Home");
                        routeData.Values.Add("action", httpException != null && httpException.GetHttpCode() == 404 ? "PageNotFound" : "Error");
                        Log.Write(exception.Message);
                        Server.ClearError();
                        Response.TrySkipIisCustomErrors = true;
                        IController errorController = new HomeController();
                        errorController.Execute(new RequestContext(Context, routeData));
                    }
                }
        """;

    [Fact]
    public void Makes_an_Application_Error_that_shows_an_error_page_middleware_that_runs_the_action_again()
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");", ErrorPage)));

        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("""
                    // Was Application_Error, which showed an error page itself: it sees every unhandled exception, and the 404 of a
                    // URL no endpoint took, which MVC 5 raised as HttpException(404); the error action runs through the app again (ADR 0231).
                    public static async Task Application_Error(HttpContext context, RequestDelegate next)
                    {
                        Exception unhandled;
                        try
                        {
                            await next(context);
                            if (context.Response.StatusCode != StatusCodes.Status404NotFound || context.Response.HasStarted || context.GetEndpoint() is not null)
                            {
                                return;
                            }

                            unhandled = new HttpException(404, $"The controller for path '{context.Request.Path}' was not found or does not implement IController.");
                        }
                        catch (Exception caught) when (!context.Response.HasStarted)
                        {
                            unhandled = caught;
                        }

                        Exception exception = unhandled;
                        if (exception != null)
                        {
                            context.Response.Clear();
                            HttpException httpException = exception as HttpException;

                            RouteData routeData = new RouteData();
                            routeData.Values.Add("controller", "Home");
                            routeData.Values.Add("action", httpException != null && httpException.GetHttpCode() == 404 ? "PageNotFound" : "Error");
                            Log.Write(exception.Message);
                            await ReExecute(context, next, routeData);
                        }
                    }

                    // Was IController.Execute(new RequestContext(..., routeData)): the action runs again through the app's pipeline (ADR 0231).
                    private static async Task ReExecute(HttpContext context, RequestDelegate next, RouteData routeData)
                    {
                        context.SetEndpoint(null);
                        context.Request.RouteValues.Clear();
                        context.Request.Path = "/" + routeData.Values["controller"] + "/" + routeData.Values["action"];
                        await next(context);
                    }
            """);
        global.ShouldContain("using Microsoft.AspNetCore.Routing;\n");
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.IndexOf("app.Use(MvcApplication.Application_Error);", StringComparison.Ordinal)
            .ShouldBeLessThan(program.IndexOf("app.UseRouting();", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_an_Application_Error_that_writes_the_response_some_other_way()
    {
        var changes = _codemod.Apply(Project(Global("            Log.Write(\"starting\");", ErrorPage.Replace("Response.TrySkipIisCustomErrors = true;", "Response.Write(\"oops\");", StringComparison.Ordinal))));

        changes.Notes.ShouldContain(n => n.Contains("Application_Error: line", StringComparison.Ordinal) && n.Contains("uses Response, an HttpApplication member", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Application_Error");
    }
}
