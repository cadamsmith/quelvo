using System.Text.RegularExpressions;

using System.Globalization;

namespace Quelvo.Codemods.Tests;

public class GlobalAsaxProgramCodemodTests
{
    private const string ProjectFile = "Orchard.Web.csproj";

    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GlobalAsaxProgram");

    private readonly GlobalAsaxProgramCodemod _codemod = new();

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

    /// <summary>A project whose Application_Start runs <paramref name="start"/>, with the given App_Start files.</summary>
    private static ProjectSnapshot Project(string start, params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Global.asax"] = "<%@ Application Inherits=\"MvcApplication\" %>",
            ["Global.asax.cs"] = $"using System.Web;\npublic class MvcApplication : HttpApplication\n{{\n    protected void Application_Start()\n    {{\n{start}    }}\n}}\n",
            ["Views/Home/Index.cshtml"] = "<p></p>",
        };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot(ProjectFile, all);
    }

    private static (string Path, string Text) Routes(string body) =>
        ("App_Start/RouteConfig.cs", $"public class RouteConfig\n{{\n    public static void RegisterRoutes(RouteCollection routes)\n    {{\n{body}\n    }}\n}}\n");

    private static (string Path, string Text) Filters(string body) =>
        ("App_Start/FilterConfig.cs", $"public class FilterConfig\n{{\n    public static void RegisterGlobalFilters(GlobalFilterCollection filters)\n    {{\n{body}\n    }}\n}}\n");

    private const string CallRoutes = "        RouteConfig.RegisterRoutes(RouteTable.Routes);\n";

    private const string CallFilters = "        FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);\n";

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

        // HandleErrorAttribute is MvcHandleError now, with no note (ADR 0192).
        changes.Notes.Count.ShouldBe(6);
        changes.Notes[0].ShouldStartWith("Program.cs: bundles keep their URLs and files, but their bodies differ: NUglify minifies them");
        changes.Notes[1].ShouldStartWith("Program.cs: the app uses [Authorize], so UseAuthorization is added, but no sign-in is configured");
        changes.Notes[2].ShouldStartWith("Global.asax.cs: Session_Start stores its values as text now");
        changes.Notes[3].ShouldStartWith("Global.asax.cs: Session_Start reads context.User for its User.");
        changes.Notes[4].ShouldStartWith("Program.cs: MVC 5 Json() wrote dates as \"/Date(ms)/\"");
        changes.Notes[5].ShouldStartWith("Modules/OrchardModule.cs: line 18: InstancePerRequest() throws on ASP.NET Core");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Deletes_Global_asax_when_nothing_is_left_in_it()
    {
        var project = Project(CallRoutes + CallFilters, Routes("        routes.MapMvcAttributeRoutes();"), Filters(""));

        var changes = _codemod.Apply(project);

        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Files["Global.asax"].ShouldBeNull();
        changes.Files["App_Start/RouteConfig.cs"].ShouldBeNull();
        changes.Files["App_Start/FilterConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("app.MapControllers();");
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("routes.MapRoute(\"Default\", \"{controller}/{action}/{id}\", new { controller = \"Home\", action = \"Index\", id = UrlParameter.Optional });",
        "name: \"Default\",\n    pattern: \"{controller=Home}/{action=Index}/{id?}\");")]
    [InlineData("routes.MapRoute(\"Files\", \"files/{*path}\", new { controller = \"Files\", action = \"Get\", path = UrlParameter.Optional });",
        "name: \"Files\",\n    pattern: \"files/{*path}\",\n    defaults: new { controller = \"Files\", action = \"Get\" });")]
    [InlineData("routes.MapRoute(name: \"Plain\", url: \"about\", defaults: new { controller = \"Pages\", action = \"About\" });",
        "name: \"Plain\",\n    pattern: \"about\",\n    defaults: new { controller = \"Pages\", action = \"About\" });")]
    [InlineData("routes.MapRoute(\"Id\", \"{controller}/{id}\", null, new { id = \"\\\\d+\" });",
        null)]
    [InlineData("routes.MapRoute(\"Num\", \"n/{id}\", new { controller = \"N\", action = \"Show\", id = \"\" }, new { id = @\"\\d+|x\" });",
        "name: \"Num\",\n    pattern: \"n/{id?}\",\n    defaults: new { controller = \"N\", action = \"Show\" },\n    constraints: new { id = \"^(\\\\d+|x)$\" });")]
    [InlineData("routes.MapRoute(\"Default\", \"{controller}/{action}/{id}\", new { controller = \"Home\", action = \"Index\", id = String.Empty });",
        "name: \"Default\",\n    pattern: \"{controller=Home}/{action=Index}/{id?}\");")]
    [InlineData("routes.MapRoute(\"Validation\", \"Validation/{action}\", new { controller = \"Validation\", action = string.Empty });",
        "name: \"Validation\",\n    pattern: \"Validation/{action?}\",\n    defaults: new { controller = \"Validation\" });")]
    [InlineData("routes.MapRoute(\"Refs\", \"{repositoryName}.git/info/refs\", new { controller = \"Git\", action = \"Refs\" }, new { method = new HttpMethodConstraint(\"GET\") });",
        "name: \"Refs\",\n    pattern: \"{repositoryName}.git/info/refs\",\n    defaults: new { controller = \"Git\", action = \"Refs\" },\n    constraints: new { method = new HttpMethodRouteConstraint(\"GET\") });")]
    [InlineData("routes.MapRoute(\"Pack\", \"{repo}.git/{id}\", new { controller = \"Git\", action = \"Pack\" }, new { method = new System.Web.Routing.HttpMethodConstraint(\"GET\", \"POST\"), id = @\"\\d+\" });",
        "name: \"Pack\",\n    pattern: \"{repo}.git/{id}\",\n    defaults: new { controller = \"Git\", action = \"Pack\" },\n    constraints: new { method = new HttpMethodRouteConstraint(\"GET\", \"POST\"), id = \"^(\\\\d+)$\" });")]
    public void Translates_MapRoute(string mapRoute, string? expected)
    {
        var project = Project(CallRoutes, Routes("        " + mapRoute));

        var changes = _codemod.Apply(project);

        if (expected is null)
        {
            changes.Files.ContainsKey("App_Start/RouteConfig.cs").ShouldBeFalse();
            changes.Notes.ShouldContain(n => n.StartsWith("App_Start/RouteConfig.cs: RegisterRoutes is left", StringComparison.Ordinal));
        }
        else
        {
            changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("app.MapControllerRoute(\n    " + expected);
            changes.Files["App_Start/RouteConfig.cs"].ShouldBeNull();
        }
    }

    [Fact]
    public void Drops_the_favicon_IgnoreRoute_and_imports_the_method_constraint()
    {
        var project = Project(CallRoutes, Routes(
            "        routes.MapRoute(\"Refs\", \"{repo}.git/info/refs\", new { controller = \"Git\", action = \"Refs\" }, new { method = new HttpMethodConstraint(\"GET\") });\n"
            + "        routes.IgnoreRoute(\"{*favicon}\", new { favicon = @\"(.*/)?favicon.ico(/.*)?\" });\n"
            + "        routes.IgnoreRoute(\"{resource}.axd/{*pathInfo}\");"));

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("using Microsoft.AspNetCore.Routing.Constraints;");
        program.ShouldContain("constraints: new { method = new HttpMethodRouteConstraint(\"GET\") });");
        program.ShouldNotContain("favicon");
        changes.Files["App_Start/RouteConfig.cs"].ShouldBeNull();
    }

    [Fact]
    public void Drops_namespaces_when_no_two_controllers_share_a_name_and_keeps_the_route_when_they_do()
    {
        var route = Routes("        routes.MapRoute(name: \"Default\", url: \"{controller}\", defaults: new { controller = \"Home\" }, namespaces: new[] { \"Orchard.Web.Controllers\" });");
        var home = ("Controllers/HomeController.cs", "namespace Orchard.Web.Controllers { public class HomeController : Controller { } }");
        var adminHome = ("Areas/Admin/HomeController.cs", "namespace Orchard.Web.Admin { public class HomeController : Controller { } }");

        _codemod.Apply(Project(CallRoutes, route, home)).Files["Program.cs"].ShouldNotBeNull()
            .ShouldContain("app.MapControllerRoute(\n    name: \"Default\",\n    pattern: \"{controller=Home}\");");
        _codemod.Apply(Project(CallRoutes, route, home, adminHome)).Notes
            .ShouldContain(n => n.StartsWith("App_Start/RouteConfig.cs: RegisterRoutes is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Moves_the_apps_own_static_setup_and_ServicePointManager_after_Build_in_order()
    {
        var project = Project(
            "        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;\n"
            + "        MapperSetup.Configure();\n"
            + CallRoutes
            + "        LogSetup.ConfigureLogging();\n",
            Routes("        routes.MapRoute(\"Default\", \"{controller}/{action}\", new { controller = \"Home\", action = \"Index\" });"),
            ("App_Start/MapperSetup.cs", "namespace Orchard.Web.Mapping { public static class MapperSetup { public static void Configure() { } } }"),
            ("App_Start/LogSetup.cs", "namespace Orchard.Web { public static class LogSetup { public static void ConfigureLogging() { } } }"));

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("using Orchard.Web;");
        program.ShouldContain("using Orchard.Web.Mapping;");
        program.ShouldContain("using System.Net;");
        program.ShouldContain("// Application_Start's own setup, in its order (ADR 0178).\n"
                              + "ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;\n"
                              + "MapperSetup.Configure();\n"
                              + "LogSetup.ConfigureLogging();\n");
        program.IndexOf("MapperSetup.Configure();", StringComparison.Ordinal)
            .ShouldBeGreaterThan(program.IndexOf("var app = builder.Build();", StringComparison.Ordinal));
        changes.Files["Global.asax.cs"].ShouldBeNull();
    }

    [Theory]
    // Arguments, an instance or unknown receiver, a method that returns something, or a class the project doesn't have.
    [InlineData("        LogSetup.ConfigureLogging(true);\n")]
    [InlineData("        LogSetup.Start();\n")]
    [InlineData("        Elmah.ErrorLog.Init();\n")]
    [InlineData("        LogSetup.Create();\n")]
    // Setup of MVC itself.
    [InlineData("        LogSetup.Engines();\n")]
    public void Leaves_other_calls_in_Application_Start(string call)
    {
        var project = Project(call, ("App_Start/LogSetup.cs",
            "public static class LogSetup { public static void ConfigureLogging() { } public void Start() { } public static int Create() => 0;"
            + " public static void Engines() { ViewEngines.Engines.Clear(); } }"));

        var changes = _codemod.Apply(project);

        // ADR 0231: they stay in Application_Start, now static, which Program.cs calls once the app is built.
        changes.Notes.ShouldContain(n => n.StartsWith($"Global.asax.cs: Application_Start still does `{call.Trim()}`", StringComparison.Ordinal));
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldNotContain("LogSetup");
        program.IndexOf("MvcApplication.Application_Start();", StringComparison.Ordinal)
            .ShouldBeGreaterThan(program.IndexOf("var app = builder.Build();", StringComparison.Ordinal));
        changes.Files["Global.asax.cs"].ShouldBe(
            "using System.Web;\npublic static class MvcApplication\n{\n"
            + "    // Was Application_Start: Program.cs calls it once the app is built, after what moved there (ADR 0231).\n"
            + $"    internal static void Application_Start()\n    {{\n{call}    }}\n}}\n");
        changes.Files["Global.asax"].ShouldBeNull(); // nothing hosts it as an HttpApplication now
    }

    [Fact]
    public void Drops_a_first_Clear_and_an_image_IgnoreRoute_but_not_a_Clear_with_areas()
    {
        var routes = Routes("        routes.Clear();\n"
                            + "        routes.IgnoreRoute(\"{*appleicon}\", new { appleicon = @\"apple-touch-icon-.*\\.png(/.*)?\" });\n"
                            + "        routes.MapRoute(\"Default\", \"{controller}/{action}\", new { controller = \"Home\", action = \"Index\" });");

        var changes = _codemod.Apply(Project(CallRoutes, routes));

        changes.Files["App_Start/RouteConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("apple-touch-icon");

        var area = ("Areas/Admin/AdminAreaRegistration.cs",
            "public class AdminAreaRegistration : AreaRegistration { public override string AreaName => \"Admin\"; public override void RegisterArea(AreaRegistrationContext context) { } }");
        _codemod.Apply(Project("        AreaRegistration.RegisterAllAreas();\n" + CallRoutes, routes, area)).Notes
            .ShouldContain(n => n.Contains("RegisterRoutes is left", StringComparison.Ordinal) && n.Contains("routes.Clear();", StringComparison.Ordinal));
    }

    private const string ElmahProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"ElmahCoreEx\" Version=\"3.0.0\" /></ItemGroup></Project>";

    // HandleErrorAttribute (ADR 0192)

    private static (string Path, string Text) GlobalFilters(string body) =>
        ("App_Start/FilterConfig.cs", $"public class FilterConfig\n{{\n    public static void RegisterGlobalFilters(GlobalFilterCollection filters)\n    {{\n{body}\n    }}\n}}\n");

    [Fact]
    public void A_global_HandleErrorAttribute_becomes_MvcHandleError_with_the_detailed_page_first()
    {
        var changes = _codemod.Apply(Project("        FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);\n", GlobalFilters("        filters.Add(new HandleErrorAttribute());")));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("    options.Filters.Add(new MvcHandleError());");
        program.ShouldContain("app.UseWhen(context => !MvcCustomErrors.Enabled(context), detailed => detailed.UseDeveloperExceptionPage());");
        program.ShouldContain("internal sealed class MvcHandleError : IExceptionFilter");
        program.ShouldContain("[\"CustomErrors:Mode\"]");
        program.IndexOf("UseDeveloperExceptionPage", StringComparison.Ordinal).ShouldBeLessThan(program.IndexOf("app.UseRouting();", StringComparison.Ordinal));
    }

    [Fact]
    public void A_HandleErrorAttribute_with_settings_is_dropped_with_a_note()
    {
        var changes = _codemod.Apply(Project("        FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);\n",
            GlobalFilters("        filters.Add(new HandleErrorAttribute { View = \"Oops\" });")));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcHandleError");
        changes.Notes.ShouldContain(n => n.Contains("HandleErrorAttribute with a View, Master or ExceptionType is dropped", StringComparison.Ordinal));
    }

    // Web.config modules (ADR 0190)

    private const string ModulesConfig = """
        <configuration>
          <system.web>
            <httpModules>
              <add name="Harbour" type="Harbour.Platform.HarbourModule, Harbour.Platform" />
              <add name="ErrorLog" type="Elmah.ErrorLogModule, Elmah" />
            </httpModules>
          </system.web>
          <system.webServer>
            <modules>
              <remove name="FormsAuthentication" />
              <add name="Harbour" type="Harbour.Platform.HarbourModule, Harbour.Platform" preCondition="managedHandler" />
              <add name="TelemetryCorrelationHttpModule" type="Microsoft.AspNet.TelemetryCorrelation.TelemetryCorrelationHttpModule, Microsoft.AspNet.TelemetryCorrelation" />
              <add name="Session" type="System.Web.SessionState.SessionStateModule" />
            </modules>
          </system.webServer>
        </configuration>
        """;

    [Theory]
    [InlineData("Data Source=|DataDirectory|App.db;", true)]
    [InlineData("data source=|datadirectory|\\App.mdf", true)]
    [InlineData("Data Source=.;Initial Catalog=App", false)]
    public void Points_DataDirectory_at_App_Data_when_a_connection_string_uses_it(string connectionString, bool expected)
    {
        var config = $"<configuration><connectionStrings><add name=\"App\" connectionString=\"{connectionString}\" /></connectionStrings></configuration>";

        var program = _codemod.Apply(Project("", ("Web.config", config))).Files["Program.cs"]!;

        const string line = "AppDomain.CurrentDomain.SetData(\"DataDirectory\", Path.Combine(app.Environment.ContentRootPath, \"App_Data\"));";
        program.Contains(line, StringComparison.Ordinal).ShouldBe(expected);
        if (expected)
        {
            program.ShouldContain("var app = builder.Build();\n\n// ASP.NET pointed |DataDirectory| in connection strings at App_Data; ASP.NET Core sets nothing.\n" + line + "\n");
            program.ShouldContain("using System.IO;");
        }
    }

    [Fact]
    public void Registers_a_package_module_from_Web_config_as_middleware()
    {
        var changes = _codemod.Apply(Project("", ("Web.config", ModulesConfig)));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("builder.Services.AddHttpContextAccessor();");
        program.ShouldContain("// Were Web.config <modules> (ADR 0190).\napp.UseMiddleware<Harbour.Platform.HarbourModule>();\n");
        program.Split("UseMiddleware").Length.ShouldBe(2); // once, though both sections list it; framework and ELMAH modules not at all
        program.IndexOf("app.UseMiddleware", StringComparison.Ordinal).ShouldBeGreaterThan(program.IndexOf("app.UseRouting();", StringComparison.Ordinal));
        // The private Cache-Control comes after the modules, so a response a module ends gets none (ADR 0191).
        program.IndexOf("CacheControl = \"private\"", StringComparison.Ordinal).ShouldBeGreaterThan(program.IndexOf("app.UseMiddleware", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: the Web.config modules Harbour.Platform.HarbourModule are middleware now", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_the_apps_own_module_with_a_note()
    {
        var config = """<configuration><system.webServer><modules><add name="Own" type="Harbour.Web.OwnModule" /></modules></system.webServer></configuration>""";
        var module = ("OwnModule.cs", "using System.Web;\nnamespace Harbour.Web { public class OwnModule : IHttpModule { public void Init(HttpApplication a) { } public void Dispose() { } } }");

        var changes = _codemod.Apply(Project("", ("Web.config", config), module));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("UseMiddleware");
        changes.Notes.ShouldContain(n => n.Contains("the app's own module Harbour.Web.OwnModule", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_referenced_module_that_is_not_middleware_with_a_note()
    {
        var config = """<configuration><system.webServer><modules><add name="Harbour" type="Harbour.Platform.HarbourModule, Harbour.Platform" /></modules></system.webServer></configuration>""";
        var library = new ProjectSnapshot("Harbour.Platform.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbour.Platform.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["HarbourModule.cs"] = "using System.Web;\nnamespace Harbour.Platform { public class HarbourModule : IHttpModule { public void Init(HttpApplication a) { } public void Dispose() { } } }",
        });

        var changes = _codemod.Apply(Project("", ("Web.config", config)) with { References = [library] });

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("UseMiddleware");
        changes.Notes.ShouldContain(n => n.Contains("has not converted to middleware", StringComparison.Ordinal));
    }

    [Fact]
    public void Sets_up_ElmahCoreEx_from_ELMAHs_Web_config()
    {
        var config = """
            <configuration>
              <elmah>
                <security allowRemoteAccess="false" />
                <errorLog type="Elmah.XmlFileErrorLog, Elmah" logPath="~/App_Data/elmah" />
                <errorMail from="ops@harbour.example" to="dev@harbour.example" />
                <errorFilter><test><equal binding="HttpStatusCode" value="404" type="Int32" /></test></errorFilter>
              </elmah>
              <location path="elmah.axd">
                <system.web><authorization><allow roles="Harbour.Admin, Harbour.Ops" /><deny users="*" /></authorization></system.web>
              </location>
            </configuration>
            """;

        var changes = _codemod.Apply(Project("", (ProjectFile, ElmahProject), ("Web.config", config)));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("using ElmahCore;");
        program.ShouldContain("using ElmahCore.Mvc;");
        program.ShouldContain("using System.Net;");
        program.ShouldContain("builder.Services.AddElmah<XmlFileErrorLog>(options =>\n{\n    options.Path = \"elmah.axd\";\n");
        program.ShouldContain("    options.LogPath = Path.Combine(builder.Environment.ContentRootPath, \"App_Data\", \"elmah\");\n");
        program.ShouldContain("using System.IO;");
        // <errorMail> (ADR 0191): the same people, through the Elmah:ErrorMail and Smtp settings.
        program.ShouldContain("using ElmahCore.Mvc.Notifiers;");
        program.ShouldContain("    options.Notifiers.Add(new ErrorMailNotifier(\"Email\", new EmailOptions\n    {\n"
            + "        MailSender = builder.Configuration[\"Elmah:ErrorMail:From\"] ?? builder.Configuration[\"Smtp:From\"],\n"
            + "        MailRecipient = builder.Configuration[\"Elmah:ErrorMail:To\"],\n");
        program.ShouldNotContain("MailSubjectFormat"); // no subject attribute: ElmahCoreEx's own
        program.ShouldContain("        SmtpServer = builder.Configuration[\"Elmah:ErrorMail:SmtpServer\"] ?? builder.Configuration[\"Smtp:Host\"],\n");
        program.ShouldContain("options.OnPermissionCheck = context => context.Connection.RemoteIpAddress is { } remote && (IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress)) && (context.User.IsInRole(\"Harbour.Admin\") || context.User.IsInRole(\"Harbour.Ops\"));");
        program.ShouldContain("app.UseElmah();");
        changes.Notes.ShouldContain(n => n.Contains("<errorMail>", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.Contains("<errorFilter>", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_ELMAHs_default_in_memory_log_local_only_without_a_Web_config_section()
    {
        var program = _codemod.Apply(Project("", (ProjectFile, ElmahProject))).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("builder.Services.AddElmah(options =>");
        program.ShouldNotContain("LogPath");
        program.ShouldContain("options.OnPermissionCheck = context => context.Connection.RemoteIpAddress is { } remote && (IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress));");
    }

    [Fact]
    public void Drops_DisableMvcResponseHeader()
    {
        var changes = _codemod.Apply(Project("        MvcHandler.DisableMvcResponseHeader = true;\n"));

        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("routes.MapRoute(\"Default\", \"{controller}/{action}\", new { controller = \"Home\" }, null, new[] { \"Orchard.Web.Controllers\" }, 5);")]
    [InlineData("routes.MapRoute(\"Default\", Url, new { controller = \"Home\" });")]
    [InlineData("routes.MapRoute(\"Default\", \"{controller}\", new { controller = Home });")]
    [InlineData("routes.IgnoreRoute(\"{*favicon}\");")]
    [InlineData("routes.IgnoreRoute(\"{*robots}\", new { robots = @\"(.*/)?robots.txt(/.*)?\" });")]
    [InlineData("routes.MapRoute(\"Get\", \"x/{id}\", new { controller = \"X\", action = \"Get\" }, new { method = new HttpMethodConstraint(Verb) });")]
    [InlineData("routes.MapRoute(\"Get\", \"x/{id}\", new { controller = \"X\", action = \"Get\" }, new { id = new RangeConstraint(1, 9) });")]
    [InlineData("routes.LowercaseUrls = true;")]
    [InlineData("routes.MapPageRoute(\"Old\", \"old\", \"~/Old.aspx\");")]
    public void Leaves_a_RouteConfig_it_cannot_fully_translate(string statement)
    {
        var project = Project(CallRoutes, Routes("        routes.MapMvcAttributeRoutes();\n        " + statement));

        var changes = _codemod.Apply(project);

        changes.Files.ContainsKey("App_Start/RouteConfig.cs").ShouldBeFalse();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MapControllers");
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/RouteConfig.cs: RegisterRoutes is left, because the codemod cannot translate line 6", StringComparison.Ordinal));
        changes.Files.ContainsKey("Global.asax.cs").ShouldBeFalse(); // its call stays
    }

    [Fact]
    public void Keeps_WebApiConfig_while_Web_API_controllers_are_left()
    {
        var api = ("Controllers/DogsController.cs", "using System.Web.Http;\npublic class DogsController : ApiController { }");
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.Routes.MapHttpRoute(\"DefaultApi\", \"api/{controller}/{id}\");\n    }\n}\n");
        var project = Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config, api);

        var changes = _codemod.Apply(project);

        changes.Files.ContainsKey("App_Start/WebApiConfig.cs").ShouldBeFalse();
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/WebApiConfig.cs: Register is left", StringComparison.Ordinal));
    }

    [Fact]
    public void A_camelCase_Web_API_keeps_ASP_NET_Cores_camelCase_and_notes_MVC_Json()
    {
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.MapHttpAttributeRoutes();\n"
            + "        config.Formatters.JsonFormatter.SerializerSettings.ContractResolver = new CamelCasePropertyNamesContractResolver();\n    }\n}\n");
        var home = ("Controllers/HomeController.cs", "public class HomeController : Controller { public object Data() => Json(1); }");
        var project = Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config, home);

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldNotContain("PropertyNamingPolicy");
        program.ShouldContain("builder.Services.AddControllersWithViews(options =>\n{\n    // A missing required parameter fails the request, as in MVC 5 (ADR 0191).\n    options.Filters.Add(new MvcRequiredParameters());\n})\n    .AddViewOptions(options =>");
        changes.Notes.ShouldContain(n => n.Contains("MVC Json() results were PascalCase and are now camelCase", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.Contains("Web API also answered XML", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public object Data() => Json(1);")]
    [InlineData("public object Data() => new JsonResult { Data = 1 };")]
    public void An_MVC_app_with_Json_results_keeps_MVC_5_dates(string action)
    {
        var home = ("Controllers/HomeController.cs", $"public class HomeController : Controller {{ {action} }}");

        var changes = _codemod.Apply(Project("", home));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("        options.JsonSerializerOptions.Converters.Add(new MvcJsonDateConverter());\n");
        program.ShouldContain("using System.Text.Json.Serialization;\n");
        program.ShouldContain("\n// DateTime as MVC 5 Json() (JavaScriptSerializer) wrote it");
        program.IndexOf("// DateTime as MVC 5", StringComparison.Ordinal).ShouldBeGreaterThan(program.IndexOf("app.Run();", StringComparison.Ordinal));
        program.ShouldContain("internal sealed class MvcJsonDateConverter : JsonConverter<DateTime>");
        program.ShouldContain("writer.WriteRawValue(\"\\\"\\\\/Date(\" + ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + \")\\\\/\\\"\"");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: MVC 5 Json() wrote dates as \"\\/Date(ms)\\/\"; MvcJsonDateConverter", StringComparison.Ordinal));
        changes.Notes.ShouldNotContain(n => n.Contains("Add a converter", StringComparison.Ordinal));
    }

    [Fact]
    public void An_MVC_app_with_Web_API_controllers_keeps_ISO_dates_and_says_why()
    {
        var home = ("Controllers/HomeController.cs", "public class HomeController : Controller { public object Data() => Json(1); }");
        var api = ("Controllers/TreesController.cs", "public class TreesController : ApiController { public int Get() => 1; }");

        var changes = _codemod.Apply(Project("", home, api));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcJsonDateConverter");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: MVC 5 Json() wrote dates as \"/Date(ms)/\" and Web API wrote ISO 8601", StringComparison.Ordinal));
    }

    [Fact]
    public void Restores_System_Web_s_private_cache_control_after_static_files_and_before_routing()
    {
        // ADR 0132.
        var program = _codemod.Apply(Project("", ("wwwroot/site.css", "p {}"))).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("""
            app.UseStaticFiles();

            // System.Web sent Cache-Control: private with every response the app set no caching on, so no shared cache stored a
            // signed-in page. ASP.NET Core sends nothing, and a proxy may then store it. Responses that set their own keep it (ADR 0132).
            // Only for a request a route matched: System.Web's 404 for an unknown URL had none (ADR 0191).
            app.Use((context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    if (!context.Response.Headers.ContainsKey("Cache-Control") && context.GetEndpoint() is not null)
                    {
                        context.Response.Headers.CacheControl = "private";
                    }

                    return Task.CompletedTask;
                });
                return next(context);
            });

            app.UseRouting();
            """);
        program.ShouldContain("using Microsoft.AspNetCore.Http;\n");
        program.ShouldContain("using System.Threading.Tasks;\n");
    }

    [Fact]
    public void Restores_private_cache_control_for_a_Web_API_only_app_too()
    {
        // ADR 0132: the recorded Web API 2 app sent Cache-Control: private from its controllers as well.
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.MapHttpAttributeRoutes();\n    }\n}\n");
        var project = Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config);
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        files.Remove("Views/Home/Index.cshtml");

        var program = _codemod.Apply(new ProjectSnapshot(project.ProjectFile, files)).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("context.Response.Headers.CacheControl = \"private\";");
        program.IndexOf("app.Use((context, next) =>", StringComparison.Ordinal).ShouldBeLessThan(program.IndexOf("app.MapControllers();", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("false", true)]
    [InlineData(" False ", true)]
    [InlineData("true", false)]
    [InlineData(" True ", false)]
    [InlineData(null, true)] // MVC 5's default was off
    [InlineData("yes", true)]
    public void Views_render_check_boxes_inline_and_keep_client_validation_off_when_MVC_5_had_it_off(string? value, bool off)
    {
        // ADR 0133.
        var settings = value is null ? "" : $"<add key=\"ClientValidationEnabled\" value=\"{value}\" />";
        var program = _codemod.Apply(Project("", ("Web.config", $"<configuration><appSettings>{settings}</appSettings></configuration>")))
            .Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("using Microsoft.AspNetCore.Mvc.Rendering;\n");
        program.ShouldContain("""
                .AddViewOptions(options =>
                {
                    // MVC 5 put a check box's hidden "false" input right after it; ASP.NET Core puts it at the end of the form (ADR 0133).
                    options.HtmlHelperOptions.CheckBoxHiddenInputRenderMode = CheckBoxHiddenInputRenderMode.Inline;

            """);
        if (off)
        {
            program.ShouldContain("""
                        // MVC 5's client validation was off (Web.config's ClientValidationEnabled was not true): no data-val attributes
                        // or empty validation messages (ADR 0133).
                        options.HtmlHelperOptions.ClientValidationEnabled = false;
                    });
                """);
        }
        else
        {
            program.ShouldNotContain("ClientValidationEnabled");
        }
    }

    [Fact]
    public void Client_validation_switched_on_in_code_stays_on()
    {
        var program = _codemod.Apply(Project("        HtmlHelper.ClientValidationEnabled = true;\n")).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldNotContain("ClientValidationEnabled = false");
    }

    [Fact]
    public void A_Web_API_only_app_gets_no_view_options()
    {
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.MapHttpAttributeRoutes();\n    }\n}\n");
        var project = Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config);
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        files.Remove("Views/Home/Index.cshtml");

        _codemod.Apply(new ProjectSnapshot(project.ProjectFile, files)).Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("AddViewOptions");
    }

    [Fact]
    public void An_MVC_app_without_Json_results_gets_no_date_converter()
    {
        var home = ("Controllers/HomeController.cs", "public class HomeController : Controller { public object Index() => View(); }");

        var changes = _codemod.Apply(Project("", home));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcJsonDateConverter");
        changes.Notes.ShouldNotContain(n => n.Contains("/Date(ms)", StringComparison.Ordinal));
    }

    private static (string Path, string Text) TokenView =>
        ("Views/Shared/_Layout.cshtml", "@using (Html.BeginForm(\"Logout\", \"Account\"))\n{\n    @Html.AntiForgeryToken()\n}\n@RenderBody()\n");

    [Fact]
    public void Views_with_antiforgery_tokens_keep_MVC_5s_X_Frame_Options()
    {
        var changes = _codemod.Apply(Project("", TokenView));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("using Microsoft.AspNetCore.Antiforgery;\n");
        program.ShouldContain("using Microsoft.Extensions.DependencyInjection.Extensions;\n");
        program.ShouldContain("builder.Services.AddControllersWithViews(options =>\n{\n    // A missing required parameter fails the request, as in MVC 5 (ADR 0191).\n    options.Filters.Add(new MvcRequiredParameters());\n})\n    .AddJsonOptions(options =>\n    {\n"
                              + "        options.JsonSerializerOptions.PropertyNamingPolicy = null;\n"
                              + "        options.JsonSerializerOptions.DictionaryKeyPolicy = null;\n    })\n"
                              + "    .AddViewOptions(options =>\n    {\n"
                              + "        // MVC 5 put a check box's hidden \"false\" input right after it; ASP.NET Core puts it at the end of the form (ADR 0133).\n"
                              + "        options.HtmlHelperOptions.CheckBoxHiddenInputRenderMode = CheckBoxHiddenInputRenderMode.Inline;\n"
                              + "        // MVC 5's client validation was off (Web.config's ClientValidationEnabled was not true): no data-val attributes\n"
                              + "        // or empty validation messages (ADR 0133).\n"
                              + "        options.HtmlHelperOptions.ClientValidationEnabled = false;\n    });\n\n"
                              + "// MVC 5 sent X-Frame-Options: SAMEORIGIN with every page that rendered an antiforgery token;");
        program.ShouldContain("builder.Services.Replace(ServiceDescriptor.Singleton<IAntiforgery>(services => new MvcAntiforgery(\n");
        program.ShouldContain("\n// ASP.NET Core's antiforgery, sending X-Frame-Options: SAMEORIGIN");
        program.IndexOf("// ASP.NET Core's antiforgery", StringComparison.Ordinal).ShouldBeGreaterThan(program.IndexOf("app.Run();", StringComparison.Ordinal));
        program.ShouldContain("internal sealed class MvcAntiforgery(IAntiforgery inner, IOptions<AntiforgeryOptions> options) : IAntiforgery");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: MVC 5 sent X-Frame-Options: SAMEORIGIN", StringComparison.Ordinal));
    }

    [Fact]
    public void An_app_that_suppressed_X_Frame_Options_gets_no_antiforgery_wrapper()
    {
        var changes = _codemod.Apply(Project("        AntiForgeryConfig.SuppressXFrameOptionsHeader = true;\n", TokenView));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcAntiforgery");
        changes.Notes.ShouldNotContain(n => n.Contains("X-Frame-Options", StringComparison.Ordinal));
    }

    [Fact]
    public void Views_without_antiforgery_tokens_get_no_antiforgery_wrapper()
    {
        var changes = _codemod.Apply(Project(""));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcAntiforgery");
    }

    [Fact]
    public void Reads_JSON_casing_and_XML_from_a_WebApiConfig_it_cannot_translate()
    {
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.MessageHandlers.Add(new TimingHandler());\n"
            + "        config.Formatters.JsonFormatter.SerializerSettings.ContractResolver = new CamelCasePropertyNamesContractResolver();\n"
            + "        config.Formatters.Remove(config.Formatters.XmlFormatter);\n"
            + "        config.Formatters.JsonFormatter.SerializerSettings.DateFormatString = \"yyyy-MM-dd\";\n    }\n}\n");
        var changes = _codemod.Apply(Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config));

        changes.Files.ContainsKey("App_Start/WebApiConfig.cs").ShouldBeFalse();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("PropertyNamingPolicy");
        changes.Notes.ShouldNotContain(n => n.Contains("Web API also answered XML", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/WebApiConfig.cs: line 8: `config.Formatters.JsonFormatter.SerializerSettings.DateFormatString", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Web_API_only_project_gets_AddControllers()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Global.asax.cs"] = "public class WebApiApplication : System.Web.HttpApplication { protected void Application_Start() { } }",
            ["Controllers/RatesController.cs"] = "using Microsoft.AspNetCore.Mvc;\npublic class RatesController : ControllerBase { }",
        };

        var program = _codemod.Apply(new ProjectSnapshot(ProjectFile, files)).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("builder.Services.AddControllers()");
        program.ShouldNotContain("UseAuthorization");
    }

    private const string MvcErrorFilter =
        "using Microsoft.AspNetCore.Mvc.Filters;\nnamespace Kennel.Infrastructure\n{\n    public class ApiErrors : ExceptionFilterAttribute { }\n}\n";

    [Fact]
    public void Translates_a_WebApiConfig_with_a_converted_exception_filter_and_notes_its_message_handler()
    {
        // ADR 0115.
        var config = ("App_Start/WebApiConfig.cs",
            "using Kennel.Infrastructure;\npublic static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.Formatters.Remove(config.Formatters.XmlFormatter);\n"
            + "        config.MessageHandlers.Add(new TimingHandler());\n"
            + "        config.Filters.Add(new ApiErrors());\n"
            + "        config.MapHttpAttributeRoutes();\n    }\n}\n");
        var project = Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config, ("Infrastructure/ApiErrors.cs", MvcErrorFilter));
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        files.Remove("Views/Home/Index.cshtml"); // Web API only: no views, no MVC controllers.
        var changes = _codemod.Apply(new ProjectSnapshot(project.ProjectFile, files));

        changes.Files["App_Start/WebApiConfig.cs"].ShouldBeNull();
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("using Kennel.Infrastructure;\n");
        program.ShouldContain("using Microsoft.AspNetCore.Mvc.Formatters;\n");
        program.ShouldContain("builder.Services.AddControllers(options =>\n{\n    options.Filters.Add(new ApiErrors());\n"
                              + "    // As Web API wrote them: a string as JSON, null as a 200 \"null\".\n"
                              + "    options.OutputFormatters.RemoveType<StringOutputFormatter>();\n"
                              + "    options.OutputFormatters.RemoveType<HttpNoContentOutputFormatter>();\n})");
        changes.Notes.ShouldContain("App_Start/WebApiConfig.cs: line 7: the message handler TimingHandler no longer runs: ASP.NET Core has no message "
                                    + "handlers. Rewrite it as middleware by hand, setting response headers in Response.OnStarting (see the "
                                    + "webapi2-to-controllers recipe).");
    }

    [Fact]
    public void Keeps_WebApiConfig_with_a_Web_API_filter_and_leaves_MVC_string_output_alone()
    {
        var config = ("App_Start/WebApiConfig.cs",
            "public static class WebApiConfig\n{\n    public static void Register(HttpConfiguration config)\n    {\n"
            + "        config.Filters.Add(new ApiErrors());\n    }\n}\n");
        var webApiFilter = "using System.Web.Http.Filters;\npublic class ApiErrors : ExceptionFilterAttribute { }\n";
        var home = ("Controllers/HomeController.cs", "public class HomeController : Controller { }");

        var changes = _codemod.Apply(Project("        GlobalConfiguration.Configure(WebApiConfig.Register);\n", config, ("Infrastructure/ApiErrors.cs", webApiFilter), home));

        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/WebApiConfig.cs: Register is left, because the codemod cannot translate line 5", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("OutputFormatters");
    }

    private const string CallAreas = "        AreaRegistration.RegisterAllAreas();\n";

    /// <summary>An area registration in <c>Orchard.Web.Areas.{name}</c> whose <c>RegisterArea</c> runs <paramref name="body"/>.</summary>
    private static (string Path, string Text) Area(
        string name, string body, string areaName = "", string extra = "", string newline = "\n") =>
        ($"Areas/{name}/{name}AreaRegistration.cs",
            string.Join(newline,
            [
                $"namespace Orchard.Web.Areas.{name}",
                "{",
                $"    public class {name}AreaRegistration : AreaRegistration",
                "    {",
                areaName.Length > 0 ? areaName : $"        public override string AreaName {{ get {{ return \"{name}\"; }} }}",
                "        public override void RegisterArea(AreaRegistrationContext context)",
                "        {",
                body,
                "        }",
                "    }",
                "}",
                extra,
            ]));

    private static string AreaRoute(string name) =>
        $"            context.MapRoute(\"{name}_default\", \"{name}/{{controller}}/{{action}}/{{id}}\", new {{ action = \"Index\", id = UrlParameter.Optional }});";

    private static (string Path, string Text) AreaController(string area, string name, string newline = "\n") =>
        ($"Areas/{area}/Controllers/{name}Controller.cs",
            string.Join(newline, $"namespace Orchard.Web.Areas.{area}.Controllers", "{", $"    public class {name}Controller : Controller {{ }}", "}", ""));

    [Fact]
    public void Maps_area_routes_where_RegisterAllAreas_was_and_marks_the_area_controllers()
    {
        var changes = _codemod.Apply(Project(
            CallAreas + CallRoutes,
            Routes("        routes.MapRoute(\"Default\", \"{controller}/{action}\", new { controller = \"Home\", action = \"Index\" });"),
            Area("Reports", AreaRoute("Reports")),
            Area("Admin", AreaRoute("Admin")),
            AreaController("Admin", "Pickers"),
            AreaController("Reports", "Yields"),
            ("Controllers/HomeController.cs", "namespace Orchard.Web.Controllers\n{\n    public class HomeController : Controller { }\n}\n"),
            // Its namespace only starts with the area's text: not in the area.
            ("Areas/AdminTools/ToolsController.cs", "namespace Orchard.Web.Areas.AdminTools\n{\n    public class ToolsController : Controller { }\n}\n")));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        var admin = program.IndexOf("app.MapAreaControllerRoute(\n    name: \"Admin_default\",\n    areaName: \"Admin\",\n    pattern: \"Admin/{controller}/{action=Index}/{id?}\");", StringComparison.Ordinal);
        var reports = program.IndexOf("areaName: \"Reports\"", StringComparison.Ordinal);
        var root = program.IndexOf("name: \"Default\"", StringComparison.Ordinal);
        admin.ShouldBeGreaterThan(0);
        reports.ShouldBeGreaterThan(admin); // by registration path
        root.ShouldBeGreaterThan(reports);

        changes.Files["Areas/Admin/AdminAreaRegistration.cs"].ShouldBeNull();
        changes.Files["Areas/Reports/ReportsAreaRegistration.cs"].ShouldBeNull();
        changes.Files["Areas/Admin/Controllers/PickersController.cs"].ShouldBe(
            "namespace Orchard.Web.Areas.Admin.Controllers\n{\n    [Area(\"Admin\")]\n    public class PickersController : Controller { }\n}\n");
        changes.Files["Areas/Reports/Controllers/YieldsController.cs"].ShouldNotBeNull().ShouldContain("[Area(\"Reports\")]\n    public class YieldsController");
        changes.Files.ShouldNotContainKey("Controllers/HomeController.cs");
        changes.Files.ShouldNotContainKey("Areas/AdminTools/ToolsController.cs");
        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Notes.ShouldNotContain(n => n.Contains("RegisterAllAreas", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("        public override string AreaName => \"Admin\";")]
    [InlineData("        public override string AreaName { get => \"Admin\"; }")]
    public void Reads_an_expression_bodied_AreaName(string areaName)
    {
        var changes = _codemod.Apply(Project(CallAreas, Area("Admin", AreaRoute("Admin"), areaName)));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("areaName: \"Admin\"");
    }

    [Fact]
    public void Keeps_crlf_and_the_attributes_already_on_an_area_controller()
    {
        var controllers = ("Areas/Admin/Controllers/Controllers.cs", string.Join("\r\n",
            "namespace Orchard.Web.Areas.Admin.Controllers",
            "{",
            "    [Authorize]",
            "    public class PickersController : Controller { }",
            "",
            "    [Area(\"Admin\")]",
            "    public class RowsController : Controller { }",
            "",
            "    public abstract class AdminBaseController : Controller { }",
            "}",
            ""));

        var changes = _codemod.Apply(Project(CallAreas, Area("Admin", AreaRoute("Admin"), newline: "\r\n"), controllers));

        changes.Files["Areas/Admin/Controllers/Controllers.cs"].ShouldBe(controllers.Item2.Replace(
            "    [Authorize]\r\n", "    [Area(\"Admin\")]\r\n    [Authorize]\r\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_a_registration_file_that_holds_more_with_a_note()
    {
        var changes = _codemod.Apply(Project(CallAreas, Area("Admin", AreaRoute("Admin"), extra: "public static class AdminMenu { }\n")));

        changes.Files.ShouldNotContainKey("Areas/Admin/AdminAreaRegistration.cs");
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("MapAreaControllerRoute");
        changes.Notes.ShouldContain(n => n.StartsWith("Areas/Admin/AdminAreaRegistration.cs: AdminAreaRegistration's routes are now in Program.cs", StringComparison.Ordinal));
    }

    [Theory]
    // Web API routes in an area (read-only-api's shape).
    // A Web API route webapi2-controllers could not put on the controllers (ADR 0114).
    [InlineData("            context.Routes.MapHttpRoute(name: \"V1_Api\", routeTemplate: \"api/v1/{controller}/{id}/{format}\");", "", "a Web API route")]
    // namespaces chose the area's controllers, which [Area] would have to say instead.
    [InlineData("            context.MapRoute(\"Admin_default\", \"Admin/{controller}/{action}\", null, new[] { \"Orchard.Web.Areas.Admin.Controllers\" });", "", "context.MapRoute")]
    [InlineData("            context.MapRoute(\"Admin_default\", Prefix + \"/{controller}\");", "", "context.MapRoute")]
    [InlineData("            context.Routes.IgnoreRoute(\"Admin/elmah.axd\");", "", "IgnoreRoute")]
    [InlineData("", "        public override string AreaName => AdminArea.Name;", "AreaName does not return a string literal")]
    public void Keeps_RegisterAllAreas_with_a_note_when_an_area_does_not_translate(string body, string areaName, string why)
    {
        var project = Project(CallAreas, Area("Admin", body, areaName), Area("Reports", AreaRoute("Reports")), AreaController("Reports", "Yields"));

        var changes = _codemod.Apply(project);

        changes.Files.ContainsKey("Global.asax.cs").ShouldBeFalse(); // nothing was removed from it
        changes.Files.Keys.ShouldNotContain(k => k.StartsWith("Areas/", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MapAreaControllerRoute");
        var note = changes.Notes.Where(n => n.Contains("RegisterAllAreas() is left", StringComparison.Ordinal)).ShouldHaveSingleItem();
        note.ShouldStartWith("Global.asax.cs: line 6: AreaRegistration.RegisterAllAreas() is left, because the codemod cannot translate Areas/Admin/AdminAreaRegistration.cs: AdminAreaRegistration");
        note.ShouldContain(why);
    }

    [Fact]
    public void Drops_an_area_whose_Web_API_routes_are_on_the_controllers()
    {
        // ADR 0114: webapi2-controllers put the template on V1's controllers, which are ControllerBase now; Web API ignored areas.
        var changes = _codemod.Apply(Project(CallAreas,
            Area("V1", "            context.Routes.MapHttpRoute(\"V1_Api\", \"api/v1/{controller}/{action}/{id}\", new { id = RouteParameter.Optional });"),
            ("Areas/V1/Controllers/RatesController.cs", "namespace Orchard.Web.Areas.V1.Controllers\n{\n    public class RatesController : ControllerBase { }\n}\n")));

        changes.Files.ContainsKey("Areas/V1/V1AreaRegistration.cs").ShouldBeTrue();
        changes.Files["Areas/V1/V1AreaRegistration.cs"].ShouldBeNull();
        changes.Files.ContainsKey("Areas/V1/Controllers/RatesController.cs").ShouldBeFalse();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MapAreaControllerRoute");
        changes.Notes.ShouldNotContain(n => n.Contains("RegisterAllAreas() is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_RegisterAllAreas_when_an_area_controller_uses_RouteArea()
    {
        var controller = ("Areas/Admin/Controllers/PickersController.cs",
            "namespace Orchard.Web.Areas.Admin.Controllers\n{\n    [RouteArea(\"Admin\")]\n    public class PickersController : Controller { }\n}\n");

        var changes = _codemod.Apply(Project(CallAreas, Area("Admin", AreaRoute("Admin")), controller));

        changes.Files.Keys.ShouldNotContain(k => k.StartsWith("Areas/", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.Contains("PickersController has [RouteArea]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Program.cs", "public class Program { }", "already has a Program.cs")]
    [InlineData("Default.aspx", "<%@ Page %>", "Web Forms pages")]
    [InlineData("Tools/Seed.cs", "static class Seed { static void Main() { } }", "static Main")]
    public void Skips_a_project_it_cannot_give_a_Program_cs(string path, string text, string why)
    {
        var changes = _codemod.Apply(Project(CallRoutes, Routes("        routes.MapMvcAttributeRoutes();"), (path, text)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(why);
    }

    private const string UnityGlobal = """
        using System.Linq;
        using System.Web;
        using System.Web.Mvc;
        using Unity;
        using Unity.AspNet.Mvc;

        namespace Tides
        {
            public class MvcApplication : HttpApplication
            {
                protected void Application_Start()
                {
                    Seed.Run();
                    RegisterDependencyResolver();
                    GlobalFilters.Filters.Add((AuditFilter)DependencyResolver.Current.GetService<AuditFilter>());
                }

                private static void RegisterDependencyResolver()
                {
                    var container = new UnityContainer();
                    container.RegisterType<IClock, SystemClock>();

                    DependencyResolver.SetResolver(new UnityDependencyResolver(container));

                    var oldProvider = FilterProviders.Providers.Single(f => f is FilterAttributeFilterProvider);
                    FilterProviders.Providers.Remove(oldProvider);

                    var provider = new UnityFilterAttributeFilterProvider(container);
                    FilterProviders.Providers.Add(provider);
                }
            }
        }

        """;

    private static ProjectSnapshot UnityProject(string registerTypes = "")
    {
        var project = Project("",
            ("Seed.cs", "namespace Tides { public static class Seed { public static void Run() { } } }\n"),
            ("AuditFilter.cs", "namespace Tides.Filters { public class AuditFilter : ActionFilterAttribute { [Dependency] public IClock Clock { get; set; } } }\n"),
            ("App_Start/UnityConfig.cs", "using System;\nusing Unity;\n\nnamespace Tides\n{\n    public static class UnityConfig\n    {\n"
                                         + "        public static IUnityContainer Container => new UnityContainer();\n\n"
                                         + $"        public static void RegisterTypes(IUnityContainer container)\n        {{\n{registerTypes}        }}\n    }}\n}}\n"),
            ("App_Start/UnityMvcActivator.cs", "using Unity.AspNet.Mvc;\n\n[assembly: WebActivatorEx.PreApplicationStartMethod(typeof(Tides.UnityMvcActivator), nameof(Tides.UnityMvcActivator.Start))]\n\n"
                                               + "namespace Tides\n{\n    public static class UnityMvcActivator\n    {\n        public static void Start()\n        {\n"
                                               + "            DependencyResolver.SetResolver(new UnityDependencyResolver(UnityConfig.Container));\n        }\n    }\n}\n"),
            ("Filters/UnityFilterAttributeFilterProvider.cs", "public class UnityFilterAttributeFilterProvider : FilterAttributeFilterProvider\n{\n"
                                                              + "    private readonly IUnityContainer _container;\n\n    public UnityFilterAttributeFilterProvider(IUnityContainer container) { _container = container; }\n\n"
                                                              + "    protected override IEnumerable<FilterAttribute> GetActionAttributes(ControllerContext c, ActionDescriptor a)\n    {\n"
                                                              + "        var attributes = base.GetActionAttributes(c, a).ToList();\n        foreach (var attribute in attributes) { _container.BuildUp(attribute.GetType(), attribute); }\n"
                                                              + "        return attributes;\n    }\n}\n"));
        var files = project.Files.ToDictionary();
        files["Global.asax.cs"] = UnityGlobal;
        files[ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"Unity\" Version=\"5.11.7\" />\n"
                             + "    <PackageReference Include=\"Unity.Abstractions\" Version=\"5.11.1\" />\n    <PackageReference Include=\"Unity.Container\" Version=\"5.11.1\" />\n  </ItemGroup>\n</Project>\n";
        return new ProjectSnapshot(ProjectFile, files);
    }

    [Fact]
    public void Keeps_a_Unity_container_set_as_the_resolver_and_fills_it_after_Build()
    {
        var changes = _codemod.Apply(UnityProject());

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("var unityContainer = new UnityContainer();\nbuilder.Host.UseUnityServiceProvider(unityContainer);\n");
        program.ShouldContain("    .AddControllersAsServices();");
        program.ShouldContain("builder.Services.AddSingleton<IFilterProvider>(new UnityFilterBuildUp(unityContainer));");
        program.ShouldContain("    options.Filters.Add(new AuditFilter());");
        program.ShouldContain("using Tides.Filters;\n");
        program.ShouldContain("Seed.Run();\nMvcApplication.RegisterDependencyResolver(unityContainer);\n");
        program.IndexOf("UseUnityServiceProvider", StringComparison.Ordinal).ShouldBeLessThan(program.IndexOf("builder.Build()", StringComparison.Ordinal));
        program.IndexOf("RegisterDependencyResolver(unityContainer)", StringComparison.Ordinal).ShouldBeGreaterThan(program.IndexOf("builder.Build()", StringComparison.Ordinal));

        changes.Files["Global.asax.cs"].ShouldBe("""
            using System.Linq;
            using System.Web;
            using System.Web.Mvc;
            using Unity;

            namespace Tides
            {
                public class MvcApplication : HttpApplication
                {
                    protected void Application_Start()
                    {
                    }

                    internal static void RegisterDependencyResolver(IUnityContainer container)
                    {
                        container.RegisterType<IClock, SystemClock>();
                    }
                }
            }

            """);
        changes.Files["UnityFilterBuildUp.cs"].ShouldNotBeNull().ShouldContain("namespace Tides\n{\n    /// <summary>");
        changes.Files["App_Start/UnityMvcActivator.cs"].ShouldBeNull();
        changes.Files["App_Start/UnityConfig.cs"].ShouldBeNull();
        changes.Files["Filters/UnityFilterAttributeFilterProvider.cs"].ShouldBeNull();
        changes.Files[ProjectFile].ShouldBe("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n"
                                            + "    <PackageReference Include=\"Unity.Abstractions\" Version=\"5.11.7\" />\n    <PackageReference Include=\"Unity.Container\" Version=\"5.11.11\" />\n"
                                            + "    <PackageReference Include=\"Unity.Microsoft.DependencyInjection\" Version=\"5.11.5\" />\n  </ItemGroup>\n</Project>\n");
    }

    [Fact]
    public void Keeps_Unity_template_files_whose_RegisterTypes_registers_types()
    {
        var changes = _codemod.Apply(UnityProject("            container.RegisterType<IClock, SystemClock>();\n"));

        changes.Files.ContainsKey("App_Start/UnityMvcActivator.cs").ShouldBeFalse();
        changes.Files.ContainsKey("App_Start/UnityConfig.cs").ShouldBeFalse();
        changes.Notes.ShouldContain(n => n.Contains("UnityConfig.RegisterTypes registers types", StringComparison.Ordinal));
    }

    [Fact]
    public void Drops_the_using_of_a_namespace_whose_files_it_deleted()
    {
        var project = Project(CallRoutes + "        Seed.Run();\n",
            ("App_Start/RouteConfig.cs", "namespace Tides.App_Start\n{\npublic class RouteConfig\n{\n    public static void RegisterRoutes(RouteCollection routes)\n    {\n        routes.MapMvcAttributeRoutes();\n    }\n}\n}\n"),
            ("Seed.cs", "namespace Tides { public static class Seed { public static void Run() { } } }\n"));
        var files = project.Files.ToDictionary();
        files["Global.asax.cs"] = "using System.Web;\nusing Tides.App_Start;\n" + files["Global.asax.cs"]["using System.Web;\n".Length..]
            .Replace("    protected void Application_Start()", "    protected void Application_PreSendRequestHeaders() { Response.Headers.Remove(\"Server\"); }\n    protected void Application_Start()", StringComparison.Ordinal);

        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, files));

        changes.Files["App_Start/RouteConfig.cs"].ShouldBeNull();
        changes.Files["Global.asax.cs"].ShouldNotBeNull().ShouldNotContain("Tides.App_Start");
        changes.Files["Global.asax.cs"]!.ShouldContain("Application_PreSendRequestHeaders");
    }

    [Fact]
    public void Writes_Program_cs_beside_an_OWIN_Startup_and_notes_what_it_set_up()
    {
        const string startup = "public class Startup\n{\n    public void Configuration(IAppBuilder app)\n    {\n        app.UseCookieAuthentication(null);\n    }\n}\n";

        var changes = _codemod.Apply(Project(CallRoutes, Routes("        routes.MapMvcAttributeRoutes();"), ("Startup.cs", startup)));

        changes.Files.Keys.ShouldContain("Program.cs");
        changes.Files.Keys.ShouldNotContain("Startup.cs");
        changes.Notes.ShouldContain(n => n.StartsWith("Startup.cs: line 3: OWIN Configuration(IAppBuilder) no longer runs", StringComparison.Ordinal)
                                         && n.Contains("(UseCookieAuthentication)", StringComparison.Ordinal));
    }

    private const string CallBundles = "        BundleConfig.RegisterBundles(BundleTable.Bundles);\n";

    private static (string Path, string Text) Bundles(string body) =>
        ("App_Start/BundleConfig.cs", $"public class BundleConfig\n{{\n    public static void RegisterBundles(BundleCollection bundles)\n    {{\n{body}\n    }}\n}}\n");

    /// <summary>A project whose BundleConfig runs <paramref name="statement"/>, with these files under wwwroot.</summary>
    private static ProjectSnapshot BundleProject(string statement, params string[] files) =>
        Project(CallBundles, [Bundles("        " + statement), .. files.Select(f => ("wwwroot/" + f, "x"))]);

    [Theory]
    // {version} matches every version, in file name order, never .intellisense; the .min file is served.
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/lib").Include("~/Scripts/lib-{version}.js"));""",
        new[] { "Scripts/lib-1.9.0.js", "Scripts/lib-1.10.0.js", "Scripts/lib-1.10.0.min.js", "Scripts/lib-1.10.0.intellisense.js" },
        """.AddScriptBundle("~/bundles/lib",|"~/Scripts/lib-1.10.0.min.js",|"~/Scripts/lib-1.9.0.js")""")]
    // A prefix wildcard: .min files are in it with optimizations on, and fold into the file they replace; -vsdoc is ignored.
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/val").Include("~/Scripts/jquery.validate*"));""",
        new[] { "Scripts/jquery.validate.js", "Scripts/jquery.validate.min.js", "Scripts/jquery.validate-vsdoc.js", "Scripts/jquery.validate.unobtrusive.js" },
        """.AddScriptBundle("~/bundles/val",|"~/Scripts/jquery.validate.min.js",|"~/Scripts/jquery.validate.unobtrusive.js")""")]
    // jQuery and reset.css move first; the rest keep their listed order; a suffix wildcard.
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/b.js", "~/Scripts/a.js", "~/Scripts/jquery-3.7.1.js"));""",
        new[] { "Scripts/a.js", "Scripts/b.js", "Scripts/jquery-3.7.1.js" },
        """.AddScriptBundle("~/bundles/app",|"~/Scripts/jquery-3.7.1.js",|"~/Scripts/b.js",|"~/Scripts/a.js")""")]
    [InlineData("""bundles.Add(new StyleBundle("~/Content/css").Include("~/Content/*.css"));""",
        new[] { "Content/site.css", "Content/reset.css", "Content/site.min.css" },
        """.AddStyleBundle("~/Content/css",|"~/Content/reset.css",|"~/Content/site.min.css")""")]
    public void Registers_the_files_System_Web_served_in_its_order(string statement, string[] files, string expected)
    {
        var changes = _codemod.Apply(BundleProject(statement, files));

        changes.Notes.ShouldNotContain(n => n.Contains("BundleConfig", StringComparison.Ordinal));
        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain(string.Join("\n        ", expected.Split('|')));
        program.ShouldContain("builder.Services.AddBundling(options =>");
    }

    [Theory]
    [InlineData("""bundles.Add(new Bundle("~/bundles/raw").Include("~/Scripts/a.js"));""", "a Bundle: DragonBundles registers script and style bundles only")]
    // CDN paths it cannot render as System.Web did (ADR 0111).
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/cdn", Cdn.Url).Include("~/Scripts/a.js"));""", "a CDN path that is not an absolute URL literal")]
    [InlineData("""bundles.Add(new StyleBundle("~/Content/cdn", "https://cdn.example/a.css").Include("~/Content/a.css"));""", "a style bundle with a CDN path")]
    [InlineData("var j = new ScriptBundle(\"~/bundles/j\", \"https://cdn.example/j.js\").Include(\"~/Scripts/a.js\");\n        j.CdnFallbackExpression = Expr;\n        bundles.Add(j);", "not a string literal")]
    [InlineData("var j = new ScriptBundle(\"~/bundles/j\").Include(\"~/Scripts/a.js\");\n        j.CdnPath = \"https://cdn.example/j.js\";\n        bundles.Add(j);", "used for more than")]
    // Directives other than #if !DEBUG around EnableOptimizations = true alone.
    [InlineData("#if DEBUG\n        BundleTable.EnableOptimizations = true;\n#endif", "preprocessor directives")]
    [InlineData("#if !DEBUG\n        BundleTable.EnableOptimizations = true;\n#else\n        BundleTable.EnableOptimizations = false;\n#endif", "preprocessor directives")]
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/x").Include(Paths.App));""", "not a string literal")]
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/x").Include("~/Scripts/a*b.js"));""", "a pattern System.Web does not take")]
    [InlineData("""bundles.Add(new StyleBundle("~/bundles/x").Include("~/Scripts/a.js"));""", "~/Scripts/a.js is not a .css file")]
    [InlineData("BundleTable.EnableOptimizations = false;", "optimizations are switched by code")]
    // Only one level of subdirectories was measured (DragonBundles ADR 0018).
    [InlineData("""bundles.Add(new ScriptBundle("~/bundles/dir").IncludeDirectory("~/Scripts", "*.js", true));""", "an IncludeDirectory with subdirectories")]
    [InlineData("bundles.UseCdn = Settings.Cdn;", "the CDN is switched by code")]
    public void Leaves_a_BundleConfig_it_cannot_be_sure_of(string statement, string why)
    {
        var changes = _codemod.Apply(BundleProject(statement, "Scripts/a.js", "Scripts/app-b.js", "Scripts/app_a.js"));

        changes.Files.ContainsKey("App_Start/BundleConfig.cs").ShouldBeFalse();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Bundling");
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/BundleConfig.cs: RegisterBundles is left", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
    }

    private const string AsListed = "public class AsListedOrderer : IBundleOrderer\n{\n    public IEnumerable<BundleFile> OrderFiles(BundleContext context, IEnumerable<BundleFile> files)\n    {\n        return files;\n    }\n}\n";

    [Theory]
    // In a variable without an orderer: System.Web's default order, jQuery first.
    [InlineData("var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\", \"~/Scripts/jquery-3.7.1.js\");\n        bundles.Add(app);",
        ".AddScriptBundle(\"~/bundles/app\",|\"~/Scripts/jquery-3.7.1.js\",|\"~/Scripts/b.js\")")]
    // With an orderer that returns the files as they come: as listed, .min still served.
    [InlineData("var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\", \"~/Scripts/a.js\", \"~/Scripts/jquery-3.7.1.js\");\n        app.Orderer = new AsListedOrderer();\n        bundles.Add(app);",
        ".AddScriptBundle(\"~/bundles/app\",|\"~/Scripts/b.js\",|\"~/Scripts/a.js\",|\"~/Scripts/jquery-3.7.1.js\")")]
    [InlineData("var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.min.js\".Replace(\".min\", \"\"));\n        bundles.Add(app);", null)]
    public void Registers_a_bundle_built_in_a_variable(string statements, string? expected)
    {
        var changes = _codemod.Apply(Project(CallBundles, Bundles("        " + statements), ("App_Start/AsListedOrderer.cs", AsListed),
            ("wwwroot/Scripts/a.js", "x"), ("wwwroot/Scripts/b.js", "x"), ("wwwroot/Scripts/jquery-3.7.1.js", "x")));

        if (expected is null)
        {
            changes.Notes.ShouldContain(n => n.StartsWith("App_Start/BundleConfig.cs: RegisterBundles is left", StringComparison.Ordinal));
            return;
        }

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(string.Join("\n        ", expected.Split('|')));
        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        if (statements.Contains("Orderer", StringComparison.Ordinal))
        {
            changes.Files["App_Start/AsListedOrderer.cs"].ShouldBeNull();
        }
        else
        {
            changes.Files.ShouldNotContainKey("App_Start/AsListedOrderer.cs");
        }
    }

    [Theory]
    [InlineData("public IEnumerable<BundleFile> OrderFiles(BundleContext context, IEnumerable<BundleFile> files) => files;")]
    [InlineData("public IEnumerable<BundleFile> OrderFiles(BundleContext c, IEnumerable<BundleFile> listed) { return listed; }")]
    public void Deletes_a_nested_identity_orderer_with_the_method(string orderFiles)
    {
        var config = ("App_Start/BundleConfig.cs",
            "public class BundleConfig\n{\n    public static void RegisterBundles(BundleCollection bundles)\n    {\n"
            + "        var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\", \"~/Scripts/a.js\");\n"
            + "        app.Orderer = new Keep();\n        bundles.Add(app);\n    }\n\n"
            + $"    private class Keep : IBundleOrderer\n    {{\n        {orderFiles}\n    }}\n}}\n");

        var changes = _codemod.Apply(Project(CallBundles, config, ("wwwroot/Scripts/a.js", "x"), ("wwwroot/Scripts/b.js", "x")));

        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(".AddScriptBundle(\"~/bundles/app\",\n        \"~/Scripts/b.js\",\n        \"~/Scripts/a.js\")");
        changes.Notes.ShouldNotContain(n => n.Contains("BundleConfig", StringComparison.Ordinal));
    }

    [Theory]
    // The orderer sorts, so the order is its own.
    [InlineData("return files.OrderBy(f => f.VirtualFile.Name);", "app.Orderer = new AsListedOrderer();\nbundles.Add(app);", "is not an orderer used only here")]
    // The variable does more than get an orderer and be added.
    [InlineData("return files;", "app.Transforms.Add(new JsMinify());\nbundles.Add(app);", "used for more than an orderer and bundles.Add")]
    [InlineData("return files;", "bundles.Add(app);\nbundles.Add(app);", "used for more than an orderer and bundles.Add")]
    [InlineData("return files;", "app.Orderer = new AsListedOrderer();", "used for more than an orderer and bundles.Add")]
    // As listed, a wildcard's files come in a folder order nothing pins.
    [InlineData("return files;", "app.Include(\"~/Scripts/*.js\");\nbundles.Add(app);", "used for more than an orderer and bundles.Add")]
    public void Leaves_a_bundle_variable_it_cannot_be_sure_of(string orderFilesBody, string after, string why)
    {
        var orderer = ("App_Start/AsListedOrderer.cs", AsListed.Replace("return files;", orderFilesBody, StringComparison.Ordinal));
        var body = "        var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\");\n" + string.Join("\n", after.Split('\n').Select(l => "        " + l));

        var changes = _codemod.Apply(Project(CallBundles, Bundles(body), orderer, ("wwwroot/Scripts/a.js", "x"), ("wwwroot/Scripts/b.js", "x")));

        changes.Files.ContainsKey("App_Start/BundleConfig.cs").ShouldBeFalse();
        changes.Files.ContainsKey("App_Start/AsListedOrderer.cs").ShouldBeFalse();
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/BundleConfig.cs: RegisterBundles is left", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
    }

    [Fact]
    public void Serves_an_as_listed_wildcard_in_the_folder_listings_order()
    {
        var body = "        var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/*.js\");\n        app.Orderer = new AsListedOrderer();\n        bundles.Add(app);";

        var changes = _codemod.Apply(Project(CallBundles, Bundles(body), ("App_Start/AsListedOrderer.cs", AsListed), ("wwwroot/Scripts/b.js", "x"),
            ("wwwroot/Scripts/jquery-3.7.1.js", "x"), ("wwwroot/Scripts/a.js", "x")));

        changes.Files["Program.cs"].ShouldNotBeNull()
            .ShouldContain(".AddScriptBundle(\"~/bundles/app\",\n        \"~/Scripts/a.js\",\n        \"~/Scripts/b.js\",\n        \"~/Scripts/jquery-3.7.1.js\")");
    }

    [Fact]
    public void Leaves_an_orderer_another_class_uses()
    {
        var body = "        var app = new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\");\n        app.Orderer = new AsListedOrderer();\n        bundles.Add(app);";
        var other = ("App_Start/AdminBundles.cs", "public static class AdminBundles { public static IBundleOrderer Orderer = new AsListedOrderer(); }");

        var changes = _codemod.Apply(Project(CallBundles, Bundles(body), ("App_Start/AsListedOrderer.cs", AsListed), other, ("wwwroot/Scripts/b.js", "x")));

        changes.Notes.ShouldContain(n => n.Contains("AsListedOrderer is not an orderer used only here that returns the files as they come", StringComparison.Ordinal));
    }

    [Theory]
    // A folder's files come in ordinal, case-insensitive order (DragonBundles ADR 0018): '-' and '.' before letters and
    // digits, '_' after them, where Windows' culture sort would disagree.
    [InlineData("a-c.js", "ab.js")]
    [InlineData("app.js", "app2.js")]
    [InlineData("app-b.js", "app_a.js")]
    public void Orders_a_wildcards_files_as_System_Web_listed_them(string first, string second)
    {
        var changes = _codemod.Apply(BundleProject("""bundles.Add(new ScriptBundle("~/bundles/x").Include("~/Scripts/a*"));""",
            "Scripts/" + second, "Scripts/" + first));

        changes.Files["Program.cs"].ShouldNotBeNull()
            .ShouldContain($".AddScriptBundle(\"~/bundles/x\",\n        \"~/Scripts/{first}\",\n        \"~/Scripts/{second}\")");
    }

    [Fact]
    public void Translates_IncludeDirectory_as_the_folders_wildcard()
    {
        var changes = _codemod.Apply(BundleProject("""bundles.Add(new ScriptBundle("~/bundles/dir").IncludeDirectory("~/Scripts/app", "*.js"));""",
            "Scripts/app/b.js", "Scripts/app/A.js", "Scripts/app/x-vsdoc.js", "Scripts/app/c.css", "Scripts/app/sub/d.js"));

        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull()
            .ShouldContain(".AddScriptBundle(\"~/bundles/dir\",\n        \"~/Scripts/app/A.js\",\n        \"~/Scripts/app/b.js\")");
    }

    [Fact]
    public void Skips_an_Include_of_no_file_as_System_Web_did()
    {
        var changes = _codemod.Apply(BundleProject(
            """bundles.Add(new ScriptBundle("~/bundles/x").Include("~/Scripts/missing.js", "~/Scripts/a.js", "~/Scripts/zz*"));""", "Scripts/a.js"));

        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(".AddScriptBundle(\"~/bundles/x\", \"~/Scripts/a.js\")");
        changes.Notes.ShouldContain(n => n.Contains("~/bundles/x: System.Web skipped ~/Scripts/missing.js, ~/Scripts/zz*", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_out_a_bundle_of_no_files_nothing_names_and_refuses_one_a_page_renders()
    {
        var statement = """bundles.Add(new ScriptBundle("~/bundles/gone").Include("~/Scripts/jquery-{version}.js"));""";

        var unnamed = _codemod.Apply(BundleProject(statement, "Scripts/jquery-1.7.1.min.js"));
        unnamed.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        unnamed.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("~/bundles/gone");
        unnamed.Notes.ShouldContain(n => n.Contains("~/bundles/gone is not registered: every file it lists is missing", StringComparison.Ordinal));

        var rendered = _codemod.Apply(Project(CallBundles, Bundles("        " + statement),
            ("Views/Shared/_Layout.cshtml", "@Scripts.Render(\"~/bundles/gone\")")));
        rendered.Notes.ShouldContain(n => n.StartsWith("App_Start/BundleConfig.cs: RegisterBundles is left", StringComparison.Ordinal)
                                          && n.Contains("a page uses it", StringComparison.Ordinal));
    }

    [Fact]
    public void A_first_FileSetOrderList_Clear_serves_every_bundle_as_listed_and_a_helper_method_is_followed()
    {
        var bundles = ("App_Start/BundleConfig.cs",
            "public class BundleConfig\n{\n    public static void RegisterBundles(BundleCollection bundles)\n    {\n"
            + "        bundles.FileSetOrderList.Clear();\n"
            + "        bundles.Add(new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/b.js\", \"~/Scripts/jquery-3.7.1.js\"));\n"
            + "        RegisterSingles(bundles);\n    }\n\n"
            + "    static void RegisterSingles(BundleCollection bundles)\n    {\n"
            + "        bundles.Add(new ScriptBundle(\"~/bundles/one\").Include(\"~/Scripts/a.js\"));\n    }\n}\n");

        var changes = _codemod.Apply(Project(CallBundles, bundles, ("wwwroot/Scripts/a.js", "x"), ("wwwroot/Scripts/b.js", "x"), ("wwwroot/Scripts/jquery-3.7.1.js", "x")));

        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain(".AddScriptBundle(\"~/bundles/app\",\n        \"~/Scripts/b.js\",\n        \"~/Scripts/jquery-3.7.1.js\")");
        program.ShouldContain(".AddScriptBundle(\"~/bundles/one\", \"~/Scripts/a.js\")");
    }

    [Fact]
    public void Leaves_bundles_when_optimizations_are_switched_elsewhere_or_behind_directives()
    {
        var elsewhere = _codemod.Apply(Project(CallBundles + "        BundleTable.EnableOptimizations = false;\n",
            Bundles("""        bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/a.js"));"""), ("wwwroot/Scripts/a.js", "x")));
        var directive = _codemod.Apply(Project(CallBundles,
            Bundles("#if DEBUG\n        bundles.Add(new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/a.js\"));\n#endif"), ("wwwroot/Scripts/a.js", "x")));

        elsewhere.Notes.ShouldContain(n => n.Contains("Global.asax.cs line 7 `BundleTable.EnableOptimizations = false`, so what Release served is not known", StringComparison.Ordinal));
        directive.Notes.ShouldContain(n => n.Contains("preprocessor directives", StringComparison.Ordinal));
        elsewhere.Files.ContainsKey("App_Start/BundleConfig.cs").ShouldBeFalse();
        directive.Files.ContainsKey("App_Start/BundleConfig.cs").ShouldBeFalse();
    }

    private const string RebaseWrapper =
        "public class RootedRebase : IItemTransform\n{\n    public string Process(string includedVirtualPath, string input)\n    {\n"
        + "        return new CssRewriteUrlTransform().Process(\"~\" + VirtualPathUtility.ToAbsolute(includedVirtualPath), input);\n    }\n}\n";

    [Fact]
    public void Reads_a_transform_that_only_wraps_CssRewriteUrlTransform_as_it_and_deletes_it()
    {
        var withWrapper = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css", new RootedRebase()));"""),
            ("Helpers/RootedRebase.cs", RebaseWrapper),
            ("wwwroot/Content/theme/site.css", "body { background: url(img/leaf.png); }")));
        var plain = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css", new CssRewriteUrlTransform()));"""),
            ("wwwroot/Content/theme/site.css", "body { background: url(img/leaf.png); }")));

        withWrapper.Files["Program.cs"].ShouldBe(plain.Files["Program.cs"]);
        withWrapper.Files["Helpers/RootedRebase.cs"].ShouldBeNull();
    }

    [Fact]
    public void Leaves_a_wrapping_transform_that_other_code_uses()
    {
        var changes = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css", new RootedRebase()));"""),
            ("Helpers/RootedRebase.cs", RebaseWrapper),
            ("Helpers/Other.cs", "class Other { object T = new RootedRebase(); }\n"),
            ("wwwroot/Content/theme/site.css", "body { background: url(img/leaf.png); }")));

        changes.Files.Keys.ShouldNotContain("Helpers/RootedRebase.cs");
        changes.Notes.ShouldContain(n => n.Contains("RegisterBundles is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_the_urls_of_files_legacy_served_as_written_where_rebasing_would_move_them()
    {
        var changes = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css").Include("~/Content/theme/print.css", new CssRewriteUrlTransform()).Include("~/Content/plain.css", "~/Content/skin.css"));"""),
            ("wwwroot/Content/theme/site.css", "body { background: url('img/leaf.png'); }"),
            ("wwwroot/Content/theme/print.css", "body { background: url(img/leaf.png); }"),
            ("wwwroot/Content/plain.css", "body { background: url(data:image/png;base64,AA==), url(/img/a.png), url(\"https://example.com/a.png\"); }"),
            ("wwwroot/Content/skin.css", "body { background: url(../img/b.png); }"),
            ("wwwroot/Content/skin.min.css", "body{background:url(../img/b.png)}")));

        // site.css and the skin.min.css served for skin.css: plain.css has no relative url(), print.css was rebased.
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(
            """
                .AddStyleBundle("~/bundles/css", o =>
                    {
                        o.KeepUrlsIn.Add("~/Content/theme/site.css");
                        o.KeepUrlsIn.Add("~/Content/skin.min.css");
                    },
            """.ReplaceLineEndings("\n"));
        changes.Notes.ShouldNotContain(n => n.Contains("url()", StringComparison.Ordinal));
    }

    [Theory]
    // No CssRewriteUrlTransform at all: the whole bundle as written.
    [InlineData("""bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css"));""", """.AddStyleBundle("~/bundles/css", o => o.RebaseUrls = false, "~/Content/theme/site.css")""")]
    // In the bundle's folder both resolve the same: nothing to keep.
    [InlineData("""bundles.Add(new StyleBundle("~/Content/theme/css").Include("~/Content/theme/site.css"));""", """.AddStyleBundle("~/Content/theme/css", "~/Content/theme/site.css")""")]
    // One kept file in a bundle that also rebases.
    [InlineData("""bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css").Include("~/Content/a.css", new CssRewriteUrlTransform()));""",
        """.AddStyleBundle("~/bundles/css", o => o.KeepUrlsIn.Add("~/Content/theme/site.css"),""")]
    public void Keeps_urls_per_bundle_or_per_file(string statement, string expected)
    {
        var project = Project(CallBundles, Bundles("        " + statement),
            ("wwwroot/Content/theme/site.css", "body { background: url(img/leaf.png); }"),
            ("wwwroot/Content/a.css", "x"));

        var changes = _codemod.Apply(project);

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(expected);
        _codemod.Apply(new ProjectSnapshot(ProjectFile, Applied(project.Files, changes))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_file_included_both_with_and_without_the_url_rewrite()
    {
        var changes = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/theme/site.css").Include("~/Content/theme/site.css", new CssRewriteUrlTransform()));"""),
            ("wwwroot/Content/theme/site.css", "body { background: url(img/leaf.png); }")));

        changes.Notes.ShouldContain(n => n.Contains("~/Content/theme/site.css is included both with and without CssRewriteUrlTransform", StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_bundle_files_from_the_project_folder_while_they_are_still_there()
    {
        var project = Project(CallBundles,
            Bundles("""
                        bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/app.js"));
                        bundles.Add(new StyleBundle("~/bundles/css").Include("~/Content/site.css"));
                """.ReplaceLineEndings("\n")),
            ("Scripts/app.js", "x"),
            ("Content/site.css", "body { background: url(img/a.png); } @font-face { src: url('../fonts/a.woff?v=1#x'); } a { b: url(/c.png) url(data:x) url(../../out.png) url(../Pics/p.png); }"),
            ("fonts/a.woff", ""),
            ("pics/p.png", ""),
            ("Images/logo.png", ""));

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("    options.SourceRoot = \".\";\n});");
        program.ShouldNotContain("app.UseStaticFiles();");
        program.ShouldContain(""".AddStyleBundle("~/bundles/css", o => o.RebaseUrls = false, "~/Content/site.css")""");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: the bundles use DragonBundles, which Orchard.Web.csproj does not reference: add <PackageReference Include=\"DragonBundles\" Version=\"0.9.0\" />", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: DragonBundles reads the bundle files from the project folder (SourceRoot), where they still are, and serves Scripts/, Content/, fonts/, Pics/, bundles/ from there", StringComparison.Ordinal)
                                         && n.Contains("<Content Include=\"Scripts\\**;Content\\**;fonts\\**;pics\\**\" CopyToPublishDirectory=\"PreserveNewest\" />", StringComparison.Ordinal));
        changes.Notes.ShouldNotContain(n => n.Contains("dragon-bundles#", StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: static files are still at the project root. UseBundling serves only Scripts/, Content/, fonts/, Pics/, bundles/ from there, so ", StringComparison.Ordinal) && n.Contains("Images/", StringComparison.Ordinal) && n.Contains("pics/", StringComparison.Ordinal) && n.Contains(" are not served", StringComparison.Ordinal));
        changes.Notes.ShouldContain("Program.cs: the bundles' CSS url()s point into Pics/, but the folder is pics/. That works on a file system that ignores case; on Linux they 404. Make the url()s or the folder name match.");
        changes.Notes.ShouldNotContain(n => n.Contains("FileNotFoundException", StringComparison.Ordinal));
    }

    [Fact]
    public void Notes_bundle_files_split_between_wwwroot_and_the_project_folder()
    {
        var changes = _codemod.Apply(Project(CallBundles,
            Bundles("""        bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/app.js", "~/Lib/lib.js"));"""),
            ("wwwroot/Scripts/app.js", "x"),
            ("Lib/lib.js", "x")));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("SourceRoot");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: some bundle files are under wwwroot and some still at the project root", StringComparison.Ordinal));
    }

    [Fact]
    public void Rewrites_render_calls_it_can_resolve_and_notes_the_rest()
    {
        var project = Project(CallBundles,
            Bundles("""        bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/app.js"));"""),
            ("wwwroot/Scripts/app.js", "x"),
            ("wwwroot/Content/print.css", "x"),
            ("Views/Shared/_Layout.cshtml", "@using System.Web.Optimization\n<head>\n    @Styles.Render(\"~/Content/print.css\")\n</head>\n@Scripts.Render(\"~/bundles/APP\")\n<script>var u = '@Scripts.Url(\"~/bundles/app\")', v = '@Styles.Url(\"~/bundles/app\")';</script>\n@Scripts.Render(\"~/bundles/nope\")\n"));

        var changes = _codemod.Apply(project);

        changes.Files["Views/Shared/_Layout.cshtml"].ShouldBe(
            "@inject DragonBundles.IBundleUrls Bundles\n@using System.Web.Optimization\n<head>\n    <link href=\"~/Content/print.css\" rel=\"stylesheet\"/>\n</head>\n<script-bundle name=\"~/bundles/app\" />\n"
            + "<script>var u = '@Bundles.Script(\"~/bundles/app\")', v = '@Styles.Url(\"~/bundles/app\")';</script>\n@Scripts.Render(\"~/bundles/nope\")\n");
        changes.Notes.ShouldContain("Views/Shared/_Layout.cshtml: lines 7, 8: a Scripts or Styles call is left. Render a bundle with "
                                    + "<script-bundle name=\"...\" /> or <style-bundle name=\"...\" />, or write its URL with @inject DragonBundles.IBundleUrls Bundles "
                                    + "and @Bundles.Script(\"...\") or @Bundles.Style(\"...\") (see the bundling-replacement recipe).");
        var again = _codemod.Apply(new ProjectSnapshot(ProjectFile, Applied(project.Files, changes)));
        again.Files.ContainsKey("Views/Shared/_Layout.cshtml").ShouldBeFalse();
    }

    [Fact]
    public void Renders_a_CDN_bundle_as_System_Web_did_in_Release()
    {
        // ADR 0111: UseCdn on, a CDN path and a fallback expression; optimizations on in Release only.
        var project = Project(CallBundles,
            Bundles("        bundles.UseCdn = true;\n        var j = new ScriptBundle(\"~/bundles/j\", \"https://cdn.example/j@3.js\").Include(\"~/Scripts/j.js\");\n"
                    + "        j.CdnFallbackExpression = \"window.J\";\n        bundles.Add(j);\n"
                    + "        bundles.Add(new ScriptBundle(\"~/bundles/app\").Include(\"~/Scripts/app.js\"));\n#if !DEBUG\n        BundleTable.EnableOptimizations = true;\n#endif"),
            ("wwwroot/Scripts/j.js", "x"), ("wwwroot/Scripts/app.js", "x"),
            ("Views/Shared/_Layout.cshtml", "<body>\n    @Scripts.Render(\"~/bundles/j\")\n    @Scripts.Render(\"~/bundles/app\")\n</body>\n"));

        var changes = _codemod.Apply(project);

        changes.Files.ContainsKey("App_Start/BundleConfig.cs").ShouldBeTrue();
        changes.Files["App_Start/BundleConfig.cs"].ShouldBeNull();
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain(".AddScriptBundle(\"~/bundles/j\", \"~/Scripts/j.js\")");
        changes.Files["Views/Shared/_Layout.cshtml"].ShouldBe(
            "@inject DragonBundles.IBundleUrls Bundles\n<body>\n    <script src=\"https://cdn.example/j@@3.js\"></script>\n"
            + "    <script>(window.J)||document.write('<script src=\"@Bundles.Script(\"~/bundles/j\")\"><\\/script>');</script>\n"
            + "    <script-bundle name=\"~/bundles/app\" />\n</body>\n");
        changes.Notes.ShouldNotContain(n => n.Contains("RegisterBundles is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Renders_a_CDN_bundle_as_a_local_bundle_without_UseCdn()
    {
        var project = Project(CallBundles,
            Bundles("        bundles.Add(new ScriptBundle(\"~/bundles/j\", \"https://cdn.example/j.js\").Include(\"~/Scripts/j.js\"));"),
            ("wwwroot/Scripts/j.js", "x"),
            ("Views/Shared/_Layout.cshtml", "@Scripts.Render(\"~/bundles/j\")\n"));

        _codemod.Apply(project).Files["Views/Shared/_Layout.cshtml"].ShouldBe("<script-bundle name=\"~/bundles/j\" />\n");
    }

    [Fact]
    public void Leaves_a_CDN_fallback_in_a_view_that_names_its_own_Bundles()
    {
        var project = Project(CallBundles,
            Bundles("        bundles.UseCdn = true;\n        var j = new ScriptBundle(\"~/bundles/j\", \"https://cdn.example/j.js\").Include(\"~/Scripts/j.js\");\n"
                    + "        j.CdnFallbackExpression = \"window.J\";\n        bundles.Add(j);"),
            ("wwwroot/Scripts/j.js", "x"),
            ("Views/Shared/_Layout.cshtml", "@{ var Bundles = 1; }\n@Scripts.Render(\"~/bundles/j\")\n"));

        var changes = _codemod.Apply(project);

        changes.Files.ShouldNotContainKey("Views/Shared/_Layout.cshtml");
        changes.Notes.ShouldContain(n => n.StartsWith("Views/Shared/_Layout.cshtml: line 2: a Scripts or Styles call is left", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_BundleConfig_whose_UseCdn_is_set_elsewhere()
    {
        var project = Project(CallBundles + "        BundleTable.Bundles.UseCdn = true;\n",
            Bundles("        bundles.Add(new ScriptBundle(\"~/bundles/j\", \"https://cdn.example/j.js\").Include(\"~/Scripts/j.js\"));"),
            ("wwwroot/Scripts/j.js", "x"));

        _codemod.Apply(project).Notes.ShouldContain(n => n.StartsWith("App_Start/BundleConfig.cs: RegisterBundles is left", StringComparison.Ordinal)
                                                         && n.Contains("whether pages used the CDN is not known", StringComparison.Ordinal));
    }

    [Fact]
    public void Sets_up_the_CurrentHttpContext_holders_of_the_project_and_its_libraries()
    {
        // ADR 0113: httpcontext-current-accessor's holders read the app's IHttpContextAccessor.
        const string holder = "using System;\n\nnamespace {0}\n{{\n    public static class CurrentHttpContext\n    {{\n        public static void Configure(object accessor) {{ }}\n    }}\n}}\n";
        var project = Project("", ("CurrentHttpContext.cs", string.Format(CultureInfo.InvariantCulture, holder, "Harbor.Web"))) with
        {
            References = [new ProjectSnapshot("Harbor.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Harbor.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
                ["CurrentHttpContext.cs"] = string.Format(CultureInfo.InvariantCulture, holder, "Harbor.Core"),
            })],
        };

        var program = _codemod.Apply(project).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("using Microsoft.AspNetCore.Http;\n");
        program.ShouldContain("builder.Services.AddHttpContextAccessor();\n\nvar app = builder.Build();\n\n"
                              + "Harbor.Core.CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());\n"
                              + "Harbor.Web.CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());\n\n");
    }

    [Fact]
    public void Adds_no_accessor_without_a_CurrentHttpContext()
    {
        _codemod.Apply(Project("")).Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("HttpContextAccessor");
    }

    [Fact]
    public void In_the_pipeline_the_views_get_the_bundle_tag_helpers()
    {
        var project = Project(CallBundles,
            Bundles("""        bundles.Add(new ScriptBundle("~/bundles/app").Include("~/Scripts/app.js"));"""),
            ("wwwroot/Scripts/app.js", "x"),
            ("Views/Web.config", "<configuration><system.web.webPages.razor><pages pageBaseType=\"System.Web.Mvc.WebViewPage\"><namespaces /></pages></system.web.webPages.razor></configuration>"),
            ("Views/Shared/_Layout.cshtml", "@Scripts.Render(\"~/bundles/app\")\n"));

        var run = CodemodPipeline.Run(project.Files, CodemodPipeline.Default);

        run.Failures.ShouldBeEmpty();
        run.Tree["Views/Shared/_Layout.cshtml"].ShouldBe("<script-bundle name=\"~/bundles/app\" />\n");
        run.Tree["Views/_ViewImports.cshtml"].ShouldContain("@addTagHelper *, DragonBundles\n");
        run.Tree.ContainsKey("Views/Web.config").ShouldBeFalse();
    }

    [Fact]
    public void Leaves_projects_without_Global_asax_alone()
    {
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>
        {
            [ProjectFile] = "<Project />",
            ["Lib.cs"] = "public class Lib { }",
        });

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    private const string AutofacProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Autofac.Extensions.DependencyInjection\" Version=\"11.0.2\" /></ItemGroup></Project>";

    /// <summary>A project whose Global.asax.cs class holds <paramref name="members"/>, with an Autofac package unless told otherwise.</summary>
    private static ProjectSnapshot Container(string members, bool package = true) => new(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ProjectFile] = package ? AutofacProject : "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
        ["Global.asax"] = "<%@ Application Inherits=\"MvcApplication\" %>",
        ["Global.asax.cs"] = $"using Autofac;\nusing Autofac.Integration.Mvc;\nusing System.Web;\n\npublic class MvcApplication : HttpApplication\n{{\n{members}}}\n",
        ["Views/Home/Index.cshtml"] = "<p></p>",
    });

    private const string StartRegister = """
            protected void Application_Start()
            {
                Register();
            }

        """;

    [Fact]
    public void Moves_a_container_method_without_a_field_and_keeps_its_builder_name()
    {
        var project = Container(StartRegister + """
                private void Register()
                {
                    var cb = new ContainerBuilder();
                    cb.RegisterType<Clock>().As<IClock>();
                    var container = cb.Build();
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(container));
                }

            """);

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("""
            builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
            builder.Host.ConfigureContainer<ContainerBuilder>(cb =>
            {
                cb.RegisterType<Clock>().As<IClock>();
            });
            """);
        program.ShouldNotContain("GetAutofacRoot");
        // Nothing is left in Global.asax.cs, so it goes, and Global.asax with it.
        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Files["Global.asax"].ShouldBeNull();
    }

    [Fact]
    public void Moves_a_container_built_in_Application_Start_itself()
    {
        // ADR 0119: the statements from the ContainerBuilder through the resolver are read as a container method.
        var project = Container("""
                protected void Application_Start()
                {
                    var builder = new ContainerBuilder();
                    builder.RegisterControllers(typeof(MvcApplication).Assembly);
                    builder.RegisterType<Clock>().As<IClock>().InstancePerRequest();
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
                }

            """);

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("""
            // Was Application_Start() in Global.asax.cs: Autofac stays, through its ASP.NET Core integration (ADR 0079).
            builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
            builder.Host.ConfigureContainer<ContainerBuilder>(containerBuilder =>
            {
                containerBuilder.RegisterType<Clock>().As<IClock>().InstancePerLifetimeScope();
            });
            """);
        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Notes.ShouldNotContain(n => n.Contains("InstancePerRequest", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_container_built_in_Application_Start_around_other_code()
    {
        var project = Container("""
                protected void Application_Start()
                {
                    var builder = new ContainerBuilder();
                    builder.RegisterType<Clock>().As<IClock>();
                    RouteTable.Routes.MapRoute("Default", "{controller}/{action}");
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
                }

            """);

        var changes = _codemod.Apply(project);

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Autofac");
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: the Autofac container Application_Start builds is left", StringComparison.Ordinal)
                                         && n.Contains("line 11 `RouteTable.Routes.MapRoute(\"Default\", \"{controller}/{action}\");` (it runs between the container's statements)", StringComparison.Ordinal));
    }

    [Fact]
    public void Moved_registrations_use_the_request_lifetime_scope_ASP_NET_Core_creates()
    {
        var project = Container(StartRegister + """
                private void Register()
                {
                    var builder = new ContainerBuilder();
                    builder.RegisterType<Clock>().As<IClock>().InstancePerRequest();
                    builder.RegisterType<Ledger>().InstancePerApiRequest();
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
                }

            """);

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("    containerBuilder.RegisterType<Clock>().As<IClock>().InstancePerLifetimeScope();\n"
                              + "    containerBuilder.RegisterType<Ledger>().InstancePerLifetimeScope();\n");
        program.ShouldNotContain("InstancePerRequest");
        changes.Notes.ShouldNotContain(n => n.Contains("InstancePerRequest", StringComparison.Ordinal));
    }

    private const string AutofacConfig = """
        using System.Web.Mvc;
        using Autofac;
        using Autofac.Integration.Mvc;
        using Lantern.Web.Services;

        namespace Lantern.Web
        {
            public static class AutofacConfig
            {
                public static void Register()
                {
                    var builder = new ContainerBuilder();

                    builder.RegisterControllers(typeof(MvcApplication).Assembly);
                    builder.RegisterModelBinders(typeof(MvcApplication).Assembly);
                    builder.RegisterModelBinderProvider();
                    builder.RegisterFilterProvider();

                    builder.RegisterType<LampService>().As<ILampService>().InstancePerRequest();

                    var container = builder.Build();
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(container));
                }
            }
        }

        """;

    /// <summary>A Global.asax.cs whose Application_Start calls <c>AutofacConfig.Register()</c>, the class in its own file.</summary>
    private static ProjectSnapshot StaticContainer(string autofacConfig = AutofacConfig, params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = AutofacProject,
            ["Global.asax"] = "<%@ Application Inherits=\"Lantern.Web.MvcApplication\" %>",
            ["Global.asax.cs"] = "using System.Web;\n\nnamespace Lantern.Web\n{\n    public class MvcApplication : HttpApplication\n    {\n"
                                 + "        protected void Application_Start()\n        {\n            AutofacConfig.Register();\n        }\n    }\n}\n",
            ["App_Start/AutofacConfig.cs"] = autofacConfig,
            ["Services/LampService.cs"] = "namespace Lantern.Web.Services { public interface ILampService { } public class LampService : ILampService { } }\n",
            ["Views/Home/Index.cshtml"] = "<p></p>",
        };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot(ProjectFile, all);
    }

    [Fact]
    public void Moves_a_container_built_in_a_static_App_Start_class_and_deletes_its_file()
    {
        var project = StaticContainer();

        var changes = _codemod.Apply(project);

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("""
            // Was Register() in App_Start/AutofacConfig.cs: Autofac stays, through its ASP.NET Core integration (ADR 0079).
            builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
            builder.Host.ConfigureContainer<ContainerBuilder>(containerBuilder =>
            {
                containerBuilder.RegisterType<LampService>().As<ILampService>().InstancePerLifetimeScope();
            });
            """);
        program.ShouldContain("using Lantern.Web.Services;");
        changes.Files["App_Start/AutofacConfig.cs"].ShouldBeNull();
        changes.Files["Global.asax.cs"].ShouldBeNull();
        changes.Notes.ShouldContain(
            "App_Start/AutofacConfig.cs: dropped RegisterModelBinders() (the project has no model binders), RegisterModelBinderProvider() "
            + "(the project has no model binders), RegisterFilterProvider() (no filter is registered with Autofac or has a service property "
            + "to inject): MVC 5 integrations with nothing to do in this project. A model binder or an injected filter added later needs "
            + "ASP.NET Core's own (ADR 0083).");
        changes.Notes.ShouldNotContain(n => n.Contains("InstancePerRequest", StringComparison.Ordinal));

        var again = Applied(project.Files, changes);
        _codemod.Apply(new ProjectSnapshot(ProjectFile, again)).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Removes_only_the_method_when_the_static_class_holds_more()
    {
        var config = AutofacConfig.Replace("        public static void Register()", "        public static int Version = 2;\n\n        public static void Register()", StringComparison.Ordinal);

        var changes = _codemod.Apply(StaticContainer(config));

        var left = changes.Files["App_Start/AutofacConfig.cs"].ShouldNotBeNull();
        left.ShouldContain("public static int Version = 2;");
        left.ShouldNotContain("Register");
        left.ShouldNotContain("using Autofac.Integration.Mvc;");
    }

    [Theory]
    // The class is not static, or its method is called somewhere else too, or uses another member of the class.
    [InlineData("public static class AutofacConfig", "public class AutofacConfig", null)]
    [InlineData("var builder = new ContainerBuilder();", "var builder = new ContainerBuilder();\n            builder.RegisterInstance(Version);", "it uses Version, which stays in AutofacConfig")]
    public void Leaves_a_static_class_container_it_cannot_move(string find, string replace, string? why)
    {
        AutofacConfig.ShouldContain(find);
        var config = AutofacConfig.Replace(find, replace, StringComparison.Ordinal)
            .Replace("        public static void Register()", "        public static int Version = 2;\n\n        public static void Register()", StringComparison.Ordinal);

        var changes = _codemod.Apply(StaticContainer(config));

        changes.Files.ShouldNotContainKey("App_Start/AutofacConfig.cs");
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Autofac");
        if (why is not null)
        {
            changes.Notes.ShouldContain(n => n.StartsWith("App_Start/AutofacConfig.cs: Register is left", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Leaves_a_static_class_container_that_is_also_called_elsewhere()
    {
        var project = StaticContainer(AutofacConfig, ("Tools/Reset.cs", "namespace Lantern.Web { static class Reset { static void Run() => AutofacConfig.Register(); } }\n"));

        _codemod.Apply(project).Files.ShouldNotContainKey("App_Start/AutofacConfig.cs");
    }

    [Theory]
    [InlineData("Binders/LampBinder.cs", "public class LampBinder : IModelBinder { }", "RegisterModelBinders")]
    [InlineData("Binders/LampBinder.cs", "[ModelBinderType(typeof(Lamp))] public class LampBinder { }", "RegisterModelBinders")]
    [InlineData("Filters/AuditAttribute.cs", "public class AuditAttribute : ActionFilterAttribute { public ILampService Lamps { get; set; } }", "RegisterFilterProvider")]
    [InlineData("Filters/Registrations.cs", "static class R { static void F(ContainerBuilder b) => b.RegisterType<X>().AsActionFilterFor<HomeController>(); }", "RegisterFilterProvider")]
    public void Keeps_providers_something_in_the_project_uses(string path, string code, string provider)
    {
        var changes = _codemod.Apply(StaticContainer(AutofacConfig, (path, code + "\n")));

        changes.Files.ShouldNotContainKey("App_Start/AutofacConfig.cs");
        changes.Notes.ShouldContain(n => n.StartsWith("App_Start/AutofacConfig.cs: Register is left", StringComparison.Ordinal)
                                         && n.Contains($"builder.{provider}(", StringComparison.Ordinal));
    }

    [Fact]
    public void Registers_controllers_only_through_the_factory()
    {
        var project = Container(StartRegister + """
                private void Register()
                {
                    var builder = new ContainerBuilder();
                    builder.RegisterControllers(typeof(MvcApplication).Assembly);
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
                }

            """);

        var program = _codemod.Apply(project).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());\n\n");
        program.ShouldNotContain("ConfigureContainer");
    }

    [Theory]
    [InlineData("builder.RegisterSource(new ViewRegistrationSource());", "an MVC 5 or Web API 2 integration with no ASP.NET Core counterpart")]
    [InlineData("builder.RegisterModelBinders(typeof(Clock).Assembly);", "an MVC 5 or Web API 2 integration with no ASP.NET Core counterpart")]
    [InlineData("builder.RegisterType<Clock>().InstancePerRequest(\"tenant\");", "a tagged request scope, which ASP.NET Core does not create")]
    [InlineData("builder.RegisterModule<AutofacWebTypesModule>();", "an MVC 5 or Web API 2 integration with no ASP.NET Core counterpart")]
    [InlineData("builder.RegisterControllers(typeof(MvcApplication).Assembly).PropertiesAutowired();", "ASP.NET Core creates controllers, not Autofac")]
    [InlineData("builder.RegisterInstance(Clock);", "it uses Clock, which stays in MvcApplication")]
    [InlineData("var app = new System.Text.StringBuilder();", "it declares builder or app, which Program.cs uses")]
    [InlineData("builder.RegisterInstance(ConfigurationManager.AppSettings);", "a ConfigurationManager read other than a literal key")]
    public void Leaves_a_container_it_cannot_move_with_a_note(string statement, string why)
    {
        var project = Container(StartRegister + $$"""
                public static Clock Clock = new Clock();

                private void Register()
                {
                    var builder = new ContainerBuilder();
                    {{statement}}
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
                }

            """);

        var changes = _codemod.Apply(project);

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Autofac");
        changes.Files.ShouldNotContainKey("Global.asax.cs");
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: Register is left, because the codemod cannot move the Autofac container", StringComparison.Ordinal)
                                         && n.Contains(why, StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_a_container_whose_field_other_code_reads()
    {
        var project = Container("""
                private IContainer container;

                protected void Application_Start()
                {
                    container = Register();
                }

                protected void Session_Start()
                {
                    container.Resolve<IClock>();
                }

                private IContainer Register()
                {
                    var builder = new ContainerBuilder();
                    return builder.Build();
                }

            """);

        var changes = _codemod.Apply(project);

        changes.Notes.ShouldContain(n => n.Contains("container is also read by Session_Start", StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Autofac");
    }

    [Fact]
    public void Leaves_a_container_when_the_project_has_no_Autofac_integration_package()
    {
        var project = Container(StartRegister + """
                private void Register()
                {
                    var builder = new ContainerBuilder();
                    builder.Build();
                }

            """, package: false);

        _codemod.Apply(project).Notes.ShouldContain(n => n.Contains("the project has no Autofac.Extensions.DependencyInjection package", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_startup_code_that_uses_the_container_for_more_than_resolving()
    {
        var project = Container("""
                private IContainer container;

                protected void Application_Start()
                {
                    container = Register();
                    Warm();
                }

                private void Warm()
                {
                    Holder.Keep(container);
                }

                private IContainer Register()
                {
                    var builder = new ContainerBuilder();
                    return builder.Build();
                }

            """);

        _codemod.Apply(project).Notes.ShouldContain(n => n.Contains("Warm: line", StringComparison.Ordinal)
                                                         && n.Contains("uses container for more than resolving a service", StringComparison.Ordinal));
    }

    /// <summary>A project whose Global.asax.cs class holds Application_Start plus <paramref name="members"/>, and a view reading session.</summary>
    private static ProjectSnapshot Events(string members, string? webConfig = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Global.asax"] = "<%@ Application Inherits=\"MvcApplication\" %>",
            ["Global.asax.cs"] = $"using System;\nusing System.Web;\n\nnamespace Orchard.Web\n{{\n    public class MvcApplication : HttpApplication\n    {{\n        protected void Application_Start()\n        {{\n        }}\n{members}    }}\n}}\n",
            ["Views/Home/Index.cshtml"] = "<p>@Session[\"Picker\"]</p>",
        };
        if (webConfig is not null)
        {
            files["Web.config"] = webConfig;
        }

        return new ProjectSnapshot(ProjectFile, files);
    }

    private const string PickerStart = """

                protected void Session_Start(object sender, EventArgs e)
                {
                    Session["Picker"] = "guest";
                }

        """;

    [Fact]
    public void Makes_the_request_events_middleware_in_a_static_class()
    {
        var changes = _codemod.Apply(Events(PickerStart));

        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("public static class MvcApplication\n");
        global.ShouldContain("context.Session.SetString(\"Picker\", \"guest\");");
        global.ShouldNotContain("Application_Start");
        changes.Files["Global.asax"].ShouldBeNull();
        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("builder.Services.AddSession(options => options.Cookie.Name = \"ASP.NET_SessionId\");");
        program.ShouldContain("app.UseSession();\napp.Use(MvcApplication.Session_Start);\n");
        program.ShouldContain("using Orchard.Web;");
        changes.Notes.ShouldNotContain(n => n.Contains("still holds", StringComparison.Ordinal));
    }

    private const string Protected = "[Authorize]\npublic class AdminController : Controller { }\n";

    [Fact]
    public void Sets_up_cookie_authentication_from_forms_with_requireSSL_from_its_transforms()
    {
        // ADR 0123.
        var changes = _codemod.Apply(Project("",
            ("Web.config", """<configuration><system.web><authentication mode="Forms"><forms loginUrl="~/Account/Login" name=".ORCHARD" timeout="480" slidingExpiration="true" /></authentication></system.web></configuration>"""),
            ("Web.Release.config", """<configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform"><system.web><authentication><forms requireSSL="true" xdt:Transform="SetAttributes" /></authentication></system.web></configuration>"""),
            ("Web.Staging.config", """<configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform"><system.web><authentication><forms requireSSL="true" xdt:Transform="SetAttributes" /></authentication></system.web></configuration>"""),
            ("Controllers/AdminController.cs", Protected)));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("""
            // Was <forms> in Web.config: cookie authentication with its sign-in page, cookie name and lifetime (ADR 0123).
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options =>
                {
                    options.LoginPath = "/Account/Login";
                    options.Cookie.Name = ".ORCHARD";
                    options.ExpireTimeSpan = TimeSpan.FromMinutes(480);
                    options.SlidingExpiration = true;
                    // requireSSL: set by the Web.config transform for Production and Staging.
                    options.Cookie.SecurePolicy = builder.Environment.IsProduction() || builder.Environment.IsStaging() ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
                });
            """);
        program.ShouldContain("app.UseRouting();\napp.UseAuthentication();\napp.UseAuthorization();\n");
        program.ShouldContain("using Microsoft.AspNetCore.Authentication.Cookies;");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: cookie authentication is set up from Web.config's <forms>", StringComparison.Ordinal));
        changes.Notes.ShouldNotContain(n => n.Contains("no sign-in is configured", StringComparison.Ordinal));
    }

    [Fact]
    public void Writes_out_the_forms_defaults_ASP_NET_Core_does_not_share()
    {
        var program = _codemod.Apply(Project("",
            ("Web.config", """<configuration><system.web><authentication mode="Forms" /></system.web></configuration>"""))).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("""
                    options.LoginPath = "/login.aspx";
                    options.Cookie.Name = ".ASPXAUTH";
                    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                    options.SlidingExpiration = true;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.None;
            """);
        program.ShouldContain("app.UseRouting();\napp.UseAuthentication();\n");
    }

    [Theory]
    [InlineData("""<forms loginUrl="~/Account/Login" defaultUrl="~/Home" />""", "", "defaultUrl=\"~/Home\"")]
    [InlineData("""<forms><credentials passwordFormat="SHA1" /></forms>""", "", "it has child elements")]
    [InlineData("""<forms loginUrl="https://sso.example/login" />""", "", "loginUrl=\"https://sso.example/login\"")]
    [InlineData("""<forms />""", """<forms timeout="60" xdt:Transform="SetAttributes" />""", "Web.Release.config changes <forms> other than by setting requireSSL")]
    public void Notes_forms_it_cannot_translate_and_sets_up_no_authentication(string forms, string transform, string named)
    {
        var files = new List<(string, string)>
        {
            ("Web.config", $"<configuration><system.web><authentication mode=\"Forms\">{forms}</authentication></system.web></configuration>"),
            ("Controllers/AdminController.cs", Protected),
        };
        if (transform.Length > 0)
        {
            files.Add(("Web.Release.config", $"<configuration xmlns:xdt=\"http://schemas.microsoft.com/XML-Document-Transform\"><system.web><authentication>{transform}</authentication></system.web></configuration>"));
        }

        var changes = _codemod.Apply(Project("", [.. files]));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("AddCookie");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: Web.config uses forms authentication, but the codemod cannot set up cookie authentication", StringComparison.Ordinal)
                                         && n.Contains(named, StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.Contains("no sign-in is configured", StringComparison.Ordinal));
    }

    private const string SavesTempData =
        "public class HomeController : Controller\n{\n    public ActionResult Index()\n    {\n        TempData[\"Saved\"] = true;\n        return View();\n    }\n}\n";

    [Fact]
    public void Keeps_TempData_in_session_as_MVC_5_did()
    {
        var program = _codemod.Apply(Project("", ("Controllers/HomeController.cs", SavesTempData))).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("\n    // TempData in session, as MVC 5 kept it, not in a cookie.\n    .AddSessionStateTempDataProvider();\n");
        program.ShouldContain("builder.Services.AddSession(options => options.Cookie.Name = \"ASP.NET_SessionId\");");
        program.ShouldContain("app.UseSession();");
    }

    [Fact]
    public void Leaves_TempData_where_ASP_NET_Core_keeps_it_when_the_app_does_not_use_it()
    {
        var program = _codemod.Apply(Events(PickerStart)).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("AddSession(");
        program.ShouldNotContain("AddSessionStateTempDataProvider");
    }

    [Fact]
    public void Leaves_TempData_in_a_cookie_when_session_cannot_be_set_up()
    {
        var changes = _codemod.Apply(Project("",
            ("Web.config", """<configuration><system.web><sessionState mode="SQLServer" /></system.web></configuration>"""),
            ("Controllers/HomeController.cs", SavesTempData)));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("AddSessionStateTempDataProvider");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: the app uses session state, but Web.config sets", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_the_cookie_name_and_timeout_of_sessionState()
    {
        const string config = """<configuration><system.web><sessionState mode="InProc" cookieName="orchard.sid" timeout="45" /></system.web></configuration>""";
        var program = _codemod.Apply(Events(PickerStart, config)).Files["Program.cs"].ShouldNotBeNull();

        program.ShouldContain("""
            builder.Services.AddSession(options =>
            {
                options.Cookie.Name = "orchard.sid";
                options.IdleTimeout = TimeSpan.FromMinutes(45);
            });
            """);
        program.ShouldContain("using System;");
    }

    [Theory]
    [InlineData("""<sessionState mode="SQLServer" />""", "mode=\"SQLServer\"")]
    [InlineData("""<sessionState cookieless="true" />""", "cookieless=\"true\"")]
    [InlineData("""<sessionState mode="StateServer" />""", "mode=\"StateServer\"", "http://schemas.microsoft.com/.NetConfiguration/v2.0")]
    public void Notes_session_it_cannot_set_up_and_leaves_Session_Start(string state, string named, string? xmlns = null)
    {
        var root = xmlns is null ? "<configuration>" : $"<configuration xmlns=\"{xmlns}\">";
        var changes = _codemod.Apply(Events(PickerStart, $"{root}<system.web>{state}</system.web></configuration>"));

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("AddSession");
        changes.Notes.ShouldContain(n => n.StartsWith("Program.cs: the app uses session state, but Web.config sets", StringComparison.Ordinal) && n.Contains(named, StringComparison.Ordinal));
        changes.Notes.ShouldContain(n => n.Contains("Session_Start: the app's session is not set up in Program.cs", StringComparison.Ordinal));
    }

    [Theory]
    // The template's line: User is HttpApplication.User, the request's principal by Session_Start.
    [InlineData("Session[\"DisplayName\"] = User != null && User.Identity.IsAuthenticated ? User.Identity.Name : \"Guest\";",
        "context.Session.SetString(\"DisplayName\", Convert.ToString(context.User != null && context.User.Identity.IsAuthenticated ? context.User.Identity.Name : \"Guest\", CultureInfo.CurrentCulture));")]
    [InlineData("Session[User.Identity.Name] = $\"{User.Identity.Name}\";",
        "context.Session.SetString(context.User.Identity.Name, $\"{context.User.Identity.Name}\");")]
    // A member named User is not HttpApplication's.
    [InlineData("Session[\"Picker\"] = Accounts.User;", "context.Session.SetString(\"Picker\", Convert.ToString(Accounts.User, CultureInfo.CurrentCulture));")]
    public void Reads_User_in_Session_Start_as_context_User(string statement, string expected)
    {
        var changes = _codemod.Apply(Events($$"""

                    protected void Session_Start(object sender, EventArgs e)
                    {
                        {{statement}}
                    }

            """));

        changes.Files["Global.asax.cs"].ShouldNotBeNull().ShouldContain(expected);
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("app.Use(MvcApplication.Session_Start);");
        var readsUser = statement.Contains("= User", StringComparison.Ordinal) || statement.Contains("[User", StringComparison.Ordinal);
        changes.Notes.Any(n => n.StartsWith("Global.asax.cs: Session_Start reads context.User", StringComparison.Ordinal)).ShouldBe(readsUser);
        changes.Notes.ShouldNotContain(n => n.Contains("request events stay", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_User_in_Application_BeginRequest()
    {
        // MVC 5 ran BeginRequest before authentication, so its User was null; context.User never is.
        var changes = _codemod.Apply(Events("""

                    protected void Application_BeginRequest()
                    {
                        Trace.Write(User == null ? "anonymous" : "known");
                    }

            """));

        changes.Notes.ShouldContain(n => n.Contains("Application_BeginRequest: line", StringComparison.Ordinal) && n.Contains("uses User, an HttpApplication member", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Session[\"Picker\"] = sender.ToString();", "reads sender")]
    [InlineData("Session[\"Picker\"] = HttpContext.Current.Request.RawUrl;", "reads HttpContext.Current")]
    [InlineData("Session.Timeout = 5;", "uses Session, an HttpApplication member")]
    [InlineData("Session.Add(\"Picker\", 1);", "uses Session, an HttpApplication member")]
    public void Leaves_a_Session_Start_it_cannot_translate(string statement, string why)
    {
        var changes = _codemod.Apply(Events($$"""

                    protected void Session_Start(object sender, EventArgs e)
                    {
                        {{statement}}
                    }

            """));

        changes.Files.ShouldNotContainKey("Global.asax.cs");
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: the request events stay in MvcApplication", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("MvcApplication.");
    }

    [Theory]
    [InlineData("protected void Application_End(object sender, EventArgs e) { }")]
    [InlineData("private int visits;")]
    public void Leaves_the_class_when_a_member_cannot_go_to_a_static_class(string member)
    {
        var changes = _codemod.Apply(Events(PickerStart + "        " + member + "\n"));

        changes.Files.ShouldNotContainKey("Global.asax.cs");
        changes.Notes.ShouldContain(n => n.Contains("still holds", StringComparison.Ordinal) && n.Contains("Session_Start", StringComparison.Ordinal));
        // Session is set up all the same.
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("app.UseSession();\n");
    }

    [Fact]
    public void Runs_BeginRequest_first()
    {
        var changes = _codemod.Apply(Events("""

                    protected void Application_BeginRequest()
                    {
                        Console.WriteLine("visit");
                    }

            """));

        var program = changes.Files["Program.cs"].ShouldNotBeNull();
        program.ShouldContain("var app = builder.Build();\n\napp.Use(MvcApplication.Application_BeginRequest);\n");
        changes.Files["Global.asax.cs"].ShouldNotBeNull().ShouldContain("""
                    public static Task Application_BeginRequest(HttpContext context, RequestDelegate next)
                    {
                        Console.WriteLine("visit");

                        return next(context);
                    }
            """);
    }

    private const string ErrorHandler = """

                protected void Application_Error(object sender, EventArgs e)
                {
                    // Log it.
                    var error = Server.GetLastError();
                    if (error != null && HttpContext.Current != null)
                    {
                        Console.WriteLine(Request.RawUrl + " " + Request.Url.Host + " " + error.Message);
                    }
                }

        """;

    [Fact]
    public void Makes_Application_Error_a_middleware_that_rethrows_first_in_the_pipeline()
    {
        // ADR 0116.
        var project = Events(ErrorHandler + """
                    protected void Application_BeginRequest()
                    {
                        Console.WriteLine("visit");
                    }

            """);

        var changes = _codemod.Apply(project);

        changes.Files["Program.cs"].ShouldNotBeNull()
            .ShouldContain("var app = builder.Build();\n\napp.Use(MvcApplication.Application_Error);\napp.Use(MvcApplication.Application_BeginRequest);\n");
        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        global.ShouldContain("using Microsoft.AspNetCore.Http.Extensions;\n");
        global.ShouldContain("""
                    // Was Application_Error: sees every unhandled exception, then lets it go on to the server (ADR 0116).
                    public static async Task Application_Error(HttpContext context, RequestDelegate next)
                    {
                        try
                        {
                            await next(context);
                        }
                        catch (Exception exception)
                        {
                            // Log it.
                            var error = exception;
                            if (error != null && context != null)
                            {
                                Console.WriteLine(context.Request.GetEncodedPathAndQuery() + " " + new Uri(context.Request.GetEncodedUrl()).Host + " " + error.Message);
                            }

                            throw;
                        }
                    }
            """);
        changes.Notes.ShouldContain(n => n.StartsWith("Global.asax.cs: Application_Error is middleware now", StringComparison.Ordinal)
                                         && !n.Contains("Web API", StringComparison.Ordinal));
        changes.Files.ShouldContainKey("Global.asax");
        changes.Files["Global.asax"].ShouldBeNull();
    }

    [Theory]
    // What the response was would change: the error is cleared, or a response is written.
    [InlineData("Server.ClearError();", "uses Server, an HttpApplication member")]
    [InlineData("Response.Redirect(\"~/oops\");", "uses Response, an HttpApplication member")]
    [InlineData("Console.WriteLine(sender);", "reads sender")]
    public void Leaves_an_Application_Error_it_cannot_carry_over(string statement, string why)
    {
        var changes = _codemod.Apply(Events($$"""

                    protected void Application_Error(object sender, EventArgs e)
                    {
                        {{statement}}
                    }

            """));

        changes.Files.ShouldNotContainKey("Global.asax.cs");
        changes.Notes.ShouldContain(n => n.Contains("the request events stay in MvcApplication", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
        changes.Files["Program.cs"].ShouldNotBeNull().ShouldNotContain("Application_Error");
    }

    [Fact]
    public void Leaves_regions_balanced_when_moving_a_container_method()
    {
        var project = Container("""
                #region Startup

                protected void Application_Start()
                {
                    Register();
                }

                #endregion

                #region Container

                /// <summary>Builds the container.</summary>
                private void Register()
                {
                    var cb = new ContainerBuilder();
                    cb.RegisterType<Clock>().As<IClock>();
                    var container = cb.Build();
                    DependencyResolver.SetResolver(new AutofacDependencyResolver(container));
                }

                #endregion

                public string Name => "kept";

            """);

        var changes = _codemod.Apply(project);

        changes.Files["Program.cs"].ShouldNotBeNull().ShouldContain("cb.RegisterType<Clock>().As<IClock>();");
        var global = changes.Files["Global.asax.cs"].ShouldNotBeNull();
        Regex.Matches(global, @"#region\b").Count.ShouldBe(Regex.Matches(global, @"#endregion\b").Count);
        // The directives stay where they were; counting alone would miss a #region and an #endregion dropped together.
        global.ShouldContain("#region Container");
        global.ShouldContain("#region Startup");
        global.ShouldNotContain("Builds the container");
        global.ShouldContain("public string Name => \"kept\";");
    }
}
