using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Writes <c>Program.cs</c> from what <c>Global.asax</c> and the <c>App_Start</c> classes set up mechanically: global
/// filters, MVC routes, Web API routing, the JSON casing the app sent (recipe <c>global-asax-to-program</c>, ADR 0076), and
/// bundles, served by DragonBundles at the same URLs (recipe <c>bundling-replacement</c>, ADR 0077).
/// </summary>
/// <remarks>
/// <para>The <c>App_Start</c> classes are found by the calls in <c>Application_Start</c>: a static method of a project
/// class taking a <c>GlobalFilterCollection</c>, <c>RouteCollection</c>, <c>HttpConfiguration</c> or <c>BundleCollection</c>
/// (<c>GlobalConfiguration.Configure(X.Register)</c> included). A method is translated only when every statement in it
/// is one of these:</para>
/// <list type="bullet">
/// <item><c>filters.Add(new T(...))</c> → <c>options.Filters.Add(new T(...))</c>; <c>AuthorizeAttribute</c> →
/// <c>AuthorizeFilter</c>; <c>HandleErrorAttribute</c> is dropped with a note (its error page depended on
/// <c>customErrors</c>).</item>
/// <item><c>routes.MapRoute(name, url, defaults, constraints)</c> with literal values →
/// <c>app.MapControllerRoute</c>, defaults for URL parameters folded into the pattern (<c>{id?}</c>,
/// <c>{action=Index}</c>), in the same order; <c>routes.MapMvcAttributeRoutes()</c> → <c>app.MapControllers()</c>; the
/// template's <c>IgnoreRoute("{resource}.axd/{*pathInfo}")</c> is dropped, and so is a route's <c>namespaces</c> when no
/// two controllers share a name (it chose between them and nothing else). <c>String.Empty</c> as a default reads as "";
/// <c>HttpMethodConstraint</c> becomes <c>HttpMethodRouteConstraint</c>; the favicon <c>IgnoreRoute</c> is dropped
/// (ADR 0158).</item>
/// <item><c>config.MapHttpAttributeRoutes()</c> and the convention <c>MapHttpRoute</c> → <c>app.MapControllers()</c>,
/// only once no Web API <c>ApiController</c> is left (the <c>webapi2-controllers</c> codemod has put the route on each
/// controller); a camelCase contract resolver and removing the XML formatter are read.</item>
/// <item><c>bundles.Add(new ScriptBundle(path).Include(...))</c> and <c>StyleBundle</c> → <c>AddScriptBundle</c> and
/// <c>AddStyleBundle</c> in <c>app.UseBundling</c>, each with the files System.Web served in Release, in its order (a bundle
/// built in a variable too, with an orderer that returns the files as they come: as listed, ADR 0087); and
/// <c>@Scripts.Render</c>/<c>@Styles.Render</c> in views → <c>&lt;script-bundle&gt;</c>/<c>&lt;style-bundle&gt;</c>, or a
/// plain tag for a file that is not a bundle.</item>
/// </list>
/// <para>A translated method's file is deleted when that class is all it holds, and its call leaves
/// <c>Application_Start</c>; so does <c>AreaRegistration.RegisterAllAreas()</c> in a project with no areas. When nothing
/// is left in <c>Global.asax.cs</c>, it and <c>Global.asax</c> are deleted. <c>MvcHandler.DisableMvcResponseHeader = true</c>
/// is dropped: ASP.NET Core never sends that header. Everything else stays, failing to compile,
/// with a note: other containers, session and request events, error handling.</para>
/// <para><c>AreaRegistration.RegisterAllAreas()</c> with areas: when every registration has a literal <c>AreaName</c> and
/// a <c>RegisterArea</c> of <c>context.MapRoute</c> calls the codemod can carry (no <c>namespaces</c>), each route becomes
/// <c>app.MapAreaControllerRoute</c> where the call was, the registration files are deleted, and each controller in an
/// area's namespace (or one below it) gets <c>[Area]</c>. Otherwise the call stays with a note (ADR 0086).</para>
/// <para>An Autofac container built by a method of the global class is kept through its ASP.NET Core integration, and the
/// startup code that resolved from it runs after <c>Build()</c> (ADR 0079). Usings of namespaces gone on .NET 10 that
/// nothing in a rewritten <c>Global.asax.cs</c> needs are dropped.</para>
/// <para>Session comes from an in-process <c>&lt;sessionState&gt;</c>. When only static members and the request events are
/// left, the global class becomes a static class whose <c>Application_BeginRequest</c> and <c>Session_Start</c> are
/// middleware (ADR 0080). <c>User</c> in <c>Session_Start</c> becomes <c>context.User</c>, with a note that it needs
/// <c>UseAuthentication</c> before it (ADR 0090).</para>
/// <para>JSON keeps the casing the app sent: PascalCase (MVC 5 <c>Json()</c> and Web API's default formatter), unless
/// Web API was set to camelCase. MVC <c>Json()</c> results keep <c>"\/Date(ms)\/"</c> dates through a generated
/// <c>MvcJsonDateConverter</c> when no Web API shares the JSON options (ADR 0129). Views that render <c>@Html.AntiForgeryToken()</c> keep
/// MVC 5's <c>X-Frame-Options: SAMEORIGIN</c> on every such page through a generated <c>MvcAntiforgery</c> (ADR 0130). <c>UseAuthorization</c> is added when the app uses <c>[Authorize]</c>, with a note that
/// sign-in is not configured. <c>UseStaticFiles</c> is added when the project has <c>wwwroot</c>. After static files and
/// bundles, a middleware gives every response that sets no caching System.Web's default <c>Cache-Control: private</c> (ADR 0132).</para>
/// <para>An OWIN <c>Startup</c> is left as it is, with a note listing what its <c>Configuration</c> set up: ASP.NET Core does
/// not run it (ADR 0226). Skipped with a note: a project that has a <c>Program.cs</c>, a <c>Main</c>, or Web
/// Forms pages (rewritten to Razor Pages, ADR 0012). A <c>Program.cs</c> this codemod wrote (it starts with
/// <see cref="Header"/>) means it has run.</para>
/// </remarks>
public sealed partial class GlobalAsaxProgramCodemod : IProjectCodemod
{
    /// <summary>Program.cs's services when views render antiforgery tokens (ADR 0130).</summary>
    private const string AntiforgeryServices = """
        // MVC 5 sent X-Frame-Options: SAMEORIGIN with every page that rendered an antiforgery token; ASP.NET Core sends it
        // only when it issues a new token cookie. MvcAntiforgery sends it every time (ADR 0130).
        var defaultAntiforgery = builder.Services.Single(d => d.ServiceType == typeof(IAntiforgery)).ImplementationType!;
        builder.Services.Replace(ServiceDescriptor.Singleton<IAntiforgery>(services => new MvcAntiforgery(
            (IAntiforgery)ActivatorUtilities.CreateInstance(services, defaultAntiforgery),
            services.GetRequiredService<IOptions<AntiforgeryOptions>>())));

        """;

    /// <summary>
    /// The middleware that gives every response the app leaves without caching rules System.Web's default,
    /// <c>Cache-Control: private</c> (ADR 0132).
    /// </summary>
    private const string PrivateCacheControl = """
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

        """;

    /// <summary>What Program.cs ends with when views render antiforgery tokens (ADR 0130).</summary>
    private const string MvcAntiforgery = """
        // ASP.NET Core's antiforgery, sending X-Frame-Options: SAMEORIGIN with every token it renders, as MVC 5 did.
        internal sealed class MvcAntiforgery(IAntiforgery inner, IOptions<AntiforgeryOptions> options) : IAntiforgery
        {
            public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext)
            {
                var tokens = inner.GetAndStoreTokens(httpContext);
                if (!options.Value.SuppressXFrameOptionsHeader && !httpContext.Response.HasStarted
                    && !httpContext.Response.Headers.ContainsKey("X-Frame-Options"))
                {
                    httpContext.Response.Headers.XFrameOptions = "SAMEORIGIN";
                }

                return tokens;
            }

            public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => inner.GetTokens(httpContext);

            public Task<bool> IsRequestValidAsync(HttpContext httpContext) => inner.IsRequestValidAsync(httpContext);

            public Task ValidateRequestAsync(HttpContext httpContext) => inner.ValidateRequestAsync(httpContext);

            public void SetCookieTokenAndHeader(HttpContext httpContext) => inner.SetCookieTokenAndHeader(httpContext);
        }

        """;

    /// <summary>What Program.cs ends with when a global HandleErrorAttribute keeps MVC 5's error page (ADR 0192).</summary>
    private const string MvcHandleError = """
        // Was <customErrors mode> in Web.config, now CustomErrors:Mode (ADR 0192): On, Off, or RemoteOnly (the default), which
        // showed the detailed error to requests from the server itself and the friendly one to everyone else.
        internal static class MvcCustomErrors
        {
            public static bool Enabled(HttpContext context)
            {
                var mode = context.RequestServices.GetRequiredService<IConfiguration>()["CustomErrors:Mode"];
                if (string.Equals(mode, "On", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                // System.Web's Request.IsLocal: from the loopback address or the server's own.
                var remote = context.Connection.RemoteIpAddress;
                return !(remote is not null && (IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress)));
            }
        }

        // MVC 5's HandleErrorAttribute, registered globally: with custom errors on for the request, an exception from an action
        // renders Views/Shared/Error with a 500 and counts as handled, so nothing after it (ELMAH, an error report) sees it.
        // With custom errors off, it does nothing, and the detailed error page shows it.
        internal sealed class MvcHandleError : IExceptionFilter
        {
            public void OnException(ExceptionContext context)
            {
                if (context.ExceptionHandled || !MvcCustomErrors.Enabled(context.HttpContext))
                {
                    return;
                }

                context.Result = new ViewResult { ViewName = "Error", StatusCode = StatusCodes.Status500InternalServerError };
                context.ExceptionHandled = true;
            }
        }

        """;

    /// <summary>What Program.cs ends with when MVC controllers keep MVC 5's refusal of a missing required parameter (ADR 0191).</summary>
    private const string MvcRequiredParameters = """
        // MVC 5 refused to call an action whose parameter of a non-nullable simple type (an int id, say) had no value in the
        // request: it threw, so the request failed and was logged and reported. ASP.NET Core passes the type's default (0)
        // and runs the action. This throws MVC 5's exception instead. Web API controllers are left: Web API 2 answered 400.
        internal sealed class MvcRequiredParameters : IActionFilter
        {
            public void OnActionExecuting(ActionExecutingContext context)
            {
                if (context.ActionDescriptor is not ControllerActionDescriptor action
                    || action.ControllerTypeInfo.IsDefined(typeof(ApiControllerAttribute), inherit: true))
                {
                    return;
                }

                foreach (var parameter in action.Parameters.OfType<ControllerParameterDescriptor>())
                {
                    var info = parameter.ParameterInfo;
                    var type = info.ParameterType;
                    var source = parameter.BindingInfo?.BindingSource;
                    if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null || info.HasDefaultValue
                        || source == BindingSource.Body || source == BindingSource.Services || source == BindingSource.Special
                        || !TypeDescriptor.GetConverter(type).CanConvertFrom(typeof(string)))
                    {
                        continue;
                    }

                    var name = parameter.BindingInfo?.BinderModelName ?? parameter.Name;
                    if (context.ModelState.TryGetValue(name, out var entry) && entry.Errors.Count == 0 && entry.RawValue is not null)
                    {
                        continue;
                    }

                    throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                        "The parameters dictionary contains a null entry for parameter '{0}' of non-nullable type '{1}' for method '{2}' in '{3}'. "
                        + "An optional parameter must be a reference type, a nullable type, or be declared as an optional parameter.",
                        info.Name, type, action.MethodInfo, action.ControllerTypeInfo.FullName), "parameters");
                }
            }

            public void OnActionExecuted(ActionExecutedContext context)
            {
            }
        }

        """;

    /// <summary>What Program.cs ends with when MVC Json() results keep MVC 5's dates (ADR 0129).</summary>
    private const string MvcJsonDateConverter = """
        // DateTime as MVC 5 Json() (JavaScriptSerializer) wrote it: "\/Date(ms)\/", milliseconds since 1970 in UTC, with a
        // DateTime of unspecified kind taken as the server's local time. Reads that form or ISO 8601.
        internal sealed class MvcJsonDateConverter : JsonConverter<DateTime>
        {
            public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var text = reader.GetString();
                if (text is not null && text.StartsWith("/Date(", StringComparison.Ordinal) && text.EndsWith(")/", StringComparison.Ordinal))
                {
                    var number = text[6..^2];
                    var sign = number.IndexOfAny(['+', '-'], 1);
                    var ms = long.Parse(sign < 0 ? number : number[..sign], System.Globalization.CultureInfo.InvariantCulture);
                    return new DateTime(ms * 10000 + 621355968000000000L, DateTimeKind.Utc);
                }

                return reader.GetDateTime();
            }

            public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            {
                var ms = (value.ToUniversalTime().Ticks - 621355968000000000L) / 10000;
                writer.WriteRawValue("\"\\/Date(" + ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")\\/\"", skipInputValidation: true);
            }
        }

        """;

    public const string Header = "// Generated by quelvo (global-asax-program, ADR 0076)";

    private const string StandardIgnoreRoute = "{resource}.axd/{*pathInfo}";

    private const string HttpMethodRouteConstraint = "HttpMethodRouteConstraint";

    /// <summary>A pattern that is one catch-all parameter, <c>{*name}</c>.</summary>
    [GeneratedRegex(@"^\{\*(?<name>[A-Za-z_][A-Za-z0-9_]*)\}$")]
    private static partial Regex CatchAll();

    [GeneratedRegex(@"\{(?<star>\*?)(?<name>[A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex UrlParameter();

    public string Name => "global-asax-program";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("HttpApplication", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => new Source(f.Key, f.Value, CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var global = sources
            .SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(IsHttpApplication).Select(c => (Source: s, Class: c)))
            .FirstOrDefault();
        if (global.Class is null)
        {
            return ProjectChanges.None;
        }

        if (project.Files.TryGetValue("Program.cs", out var existing))
        {
            return existing.StartsWith(Header, StringComparison.Ordinal)
                ? ProjectChanges.None
                : Skip("the project already has a Program.cs");
        }

        if (project.Files.Keys.Any(p => p.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase)))
        {
            return Skip("Web Forms pages are rewritten to Razor Pages (ADR 0012), and their startup with them");
        }

        if (sources.Any(s => s.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Any(m => m.Identifier.ValueText == "Main" && m.Modifiers.Any(SyntaxKind.StaticKeyword))))
        {
            return Skip("the project already has a static Main");
        }

        var changes = new Translation(project, sources, global.Source, global.Class).Run();
        var owin = sources
            .SelectMany(s => s.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(m => m.Identifier.ValueText == "Configuration" && m.ParameterList.Parameters.Any(p => p.Type?.ToString() == "IAppBuilder"))
                .Select(m => (s.Path, Method: m)))
            .ToList();
        if (owin.Count == 0 || changes.Files.Count == 0)
        {
            return changes;
        }

        // The OWIN pipeline is not translated (ADR 0226): Program.cs is written, Startup is left, and the note says what no longer runs.
        var notes = changes.Notes.Concat(owin.Select(o =>
            $"{o.Path}: line {Line(o.Method)}: OWIN {o.Method.Identifier.ValueText}(IAppBuilder) no longer runs: ASP.NET Core does not call it. "
            + $"Move what it sets up ({OwinCalls(o.Method)}) to Program.cs by hand; until then, authentication and any other OWIN middleware are off (ADR 0226)."));
        return changes with { Notes = [.. notes] };
    }

    /// <summary>The calls an OWIN <c>Configuration</c> makes, for its note.</summary>
    private static string OwinCalls(MethodDeclarationSyntax method)
    {
        var calls = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(i => i.Expression is MemberAccessExpressionSyntax m ? m.Name.Identifier.ValueText : i.Expression.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return calls.Count == 0 ? "nothing it calls directly" : string.Join(", ", calls);
    }

    private ProjectChanges Skip(string why) =>
        new(new Dictionary<string, string?>(), [$"Global.asax is left: {why}. Write Program.cs by hand (see the global-asax-to-program recipe)."]);

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsHttpApplication(ClassDeclarationSyntax type) =>
        type.BaseList?.Types.FirstOrDefault()?.Type is { } baseType && SimpleName(baseType) == "HttpApplication";

    private static string SimpleName(SyntaxNode node) => node switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        _ => node.ToString(),
    };

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private sealed record Source(string Path, string Content, SyntaxNode Root);

    /// <summary>What one <c>App_Start</c> method became: lines for Program.cs, or the statements that stopped it.</summary>
    private sealed class Translated
    {
        public List<string> Filters { get; } = [];

        public List<string> Routes { get; } = [];

        public List<string> Problems { get; } = [];

        public List<string> Notes { get; } = [];

        public HashSet<string> Usings { get; } = new(StringComparer.Ordinal);

        public bool MapControllers { get; set; }

        public bool CamelCase { get; set; }

        public bool XmlRemoved { get; set; }

        public bool AuthorizeFilter { get; set; }

        /// <summary>A global HandleErrorAttribute, now MvcHandleError (ADR 0192).</summary>
        public bool HandleError { get; set; }

        /// <summary>
        /// Application_Start's own setup, kept in order for after <c>Build()</c> (ADR 0178): parameterless calls to the
        /// app's static methods (<c>LogConfig.ConfigureLogging();</c>) and <c>ServicePointManager</c> settings.
        /// </summary>
        public List<string> Startup { get; } = [];

        /// <summary>The <c>Application_Start</c> statements that <see cref="Startup"/> came from.</summary>
        public HashSet<StatementSyntax> StartupStatements { get; } = [];

        /// <summary>What <c>Application_Start</c> still did is one static method that Program.cs calls (ADR 0231).</summary>
        public bool StartLifted { get; set; }

        public List<BundleRegistration> Bundles { get; } = [];

        /// <summary>The bundle method set <c>UseCdn = true</c>: bundles with a CDN path render it (ADR 0111).</summary>
        public bool UseCdn { get; set; }

        /// <summary>Types only the translated method used (an identity bundle orderer): deleted with it.</summary>
        public HashSet<ClassDeclarationSyntax> ConsumedTypes { get; } = [];

        /// <summary>Helper methods the translated method called and only it used (ADR 0179): deleted with it.</summary>
        public HashSet<MethodDeclarationSyntax> ConsumedMethods { get; } = [];
    }

    private sealed partial class Translation(ProjectSnapshot project, List<Source> sources, Source globalSource, ClassDeclarationSyntax global)
    {
        /// <summary>
        /// Drops <c>using X;</c> where X is a project namespace whose every file this translation deleted (App_Start,
        /// typically): nothing declares it any more, so the directive alone fails to compile.
        /// </summary>
        private void DropUsingsOfDeletedNamespaces()
        {
            static IEnumerable<string> Declared(SyntaxNode root) =>
                root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString());

            var before = sources.SelectMany(s => Declared(s.Root)).ToHashSet(StringComparer.Ordinal);
            var current = sources.Select(s => (s.Path, Content: _files.TryGetValue(s.Path, out var changed) ? changed : s.Content))
                .Where(f => f.Content is not null)
                .Select(f => (f.Path, Content: f.Content!, Root: CSharpSyntaxTree.ParseText(f.Content!).GetRoot()))
                .ToList();
            var after = current.SelectMany(f => Declared(f.Root)).ToHashSet(StringComparer.Ordinal);
            var gone = before.Where(n => !after.Contains(n) && !after.Any(a => a.StartsWith(n + ".", StringComparison.Ordinal))).ToHashSet(StringComparer.Ordinal);
            if (gone.Count == 0)
            {
                return;
            }

            foreach (var (path, content, root) in current)
            {
                var dead = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                    .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null && gone.Contains(u.Name.ToString()))
                    .ToList();
                if (dead.Count > 0)
                {
                    _files[path] = root.RemoveNodes(dead, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
                }
            }
        }

        private readonly Dictionary<string, string?> _files = new(StringComparer.Ordinal);
        private readonly List<string> _notes = [];

        public ProjectChanges Run()
        {
            var start = global.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == "Application_Start");
            var statements = start?.Body?.Statements.ToList() ?? [];
            var removed = new List<StatementSyntax>();
            var program = new Translated();
            var webApi = false;
            var bundlesLeft = false;
            var container = Container(statements);
            _unity = container is null ? Unity(statements) : null;
            AreaSetup? areas = null;

            foreach (var statement in statements)
            {
                if (container is not null && container.StartStatements.Contains(statement))
                {
                    removed.Add(statement);
                    continue;
                }

                // ADR 0229: the Unity setup fills the container Program.cs gave the host, after Build(), in this order.
                if (_unity is not null && statement == _unity.Call)
                {
                    program.Startup.Add($"{global.Identifier.ValueText}.{_unity.Method.Identifier.ValueText}(unityContainer);");
                    program.StartupStatements.Add(statement);
                    if (global.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } unityNamespace)
                    {
                        program.Usings.Add(unityNamespace.Name.ToString());
                    }

                    removed.Add(statement);
                    continue;
                }

                if (_unity?.GlobalFilters.FirstOrDefault(f => f.Statement == statement) is { Filter: { } unityFilter } globalFilter)
                {
                    program.Filters.Add(unityFilter);
                    if (globalFilter.Namespace is { } filterNamespace)
                    {
                        program.Usings.Add(filterNamespace);
                    }

                    removed.Add(statement);
                    continue;
                }

                // ASP.NET Core never sends X-AspNetMvc-Version, so turning it off has nothing left to do.
                if (statement is ExpressionStatementSyntax
                    {
                        Expression: AssignmentExpressionSyntax
                        {
                            Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DisableMvcResponseHeader" } left,
                            Right: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.TrueLiteralExpression },
                        },
                    } && SimpleName(left.Expression) == "MvcHandler")
                {
                    removed.Add(statement);
                    continue;
                }

                // ADR 0231: ASP.NET Core's antiforgery prefers the NameIdentifier claim already.
                if (IsNameIdentifierClaimUid(statement))
                {
                    _notes.Add(ClaimUidNote(statement));
                    removed.Add(statement);
                    continue;
                }

                // ADR 0178: a ServicePointManager setting stays as it was, in Program.cs. It still applies to WebRequest and
                // WebClient (with SYSLIB0014), and dropping it would change which TLS versions those use.
                if (statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax spm } }
                    && SimpleName(spm.Expression) == "ServicePointManager")
                {
                    program.Startup.Add(statement.ToString().Trim());
                    program.StartupStatements.Add(statement);
                    program.Usings.Add("System.Net");
                    removed.Add(statement);
                    continue;
                }

                if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call })
                {
                    continue;
                }

                if (IsRegisterAllAreas(call))
                {
                    if (!HasAreas())
                    {
                        removed.Add(statement);
                    }
                    else if (Areas() is { Problems.Count: 0 } translatedAreas && areas is null)
                    {
                        // Area routes go where MVC 5 added them: before the routes registered after this call.
                        areas = translatedAreas;
                        program.Routes.AddRange(translatedAreas.Routes);
                        removed.Add(statement);
                    }
                    else
                    {
                        var why = Areas().Problems;
                        _notes.Add($"{globalSource.Path}: line {Line(statement)}: AreaRegistration.RegisterAllAreas() is left, because the codemod "
                                   + $"cannot translate {(why.Count > 0 ? string.Join("; ", why) : "a second call")}. Map each area's routes "
                                   + "with MapAreaControllerRoute and put [Area] on its controllers by hand.");
                    }

                    continue;
                }

                if (ConfigMethod(call) is not { } target)
                {
                    // ADR 0178: the app's own parameterless static setup runs once, after Build(), in its original order.
                    if (StartupCall(call) is { } ns)
                    {
                        program.Startup.Add(statement.ToString().Trim());
                        program.StartupStatements.Add(statement);
                        if (ns.Length > 0)
                        {
                            program.Usings.Add(ns);
                        }

                        removed.Add(statement);
                    }

                    continue;
                }

                var (kind, method, source) = target;
                if (kind == "HttpConfiguration")
                {
                    webApi = true;
                    Formatters(method, source, program);
                }

                var translated = TranslateMethod(kind, method);
                if (translated.Problems.Count > 0)
                {
                    bundlesLeft |= kind == "BundleCollection";
                    _notes.Add($"{source.Path}: {method.Identifier.ValueText} is left, because the codemod cannot translate "
                               + string.Join("; ", translated.Problems) + ".");
                    continue;
                }

                Merge(program, translated);
                program.Notes.AddRange(translated.Notes.Select(n => $"{source.Path}: {n}"));
                removed.Add(statement);
                var type = (ClassDeclarationSyntax)method.Parent!;
                if (type.Members.Count(m => !translated.ConsumedTypes.Contains(m) && !translated.ConsumedMethods.Contains(m)) == 1
                    && source.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count(t => !translated.ConsumedTypes.Contains(t)) == 1)
                {
                    _files[source.Path] = null;
                }
                else
                {
                    _notes.Add($"{source.Path}: {type.Identifier.ValueText}.{method.Identifier.ValueText} is now in Program.cs; "
                               + "the file holds more, so it is kept. Delete the method by hand.");
                }

                // An identity orderer in a file of its own goes with the method that used it.
                foreach (var consumed in translated.ConsumedTypes.Where(t => t.SyntaxTree != method.SyntaxTree))
                {
                    var holder = sources.First(s => s.Root.SyntaxTree == consumed.SyntaxTree);
                    if (holder.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count() == 1)
                    {
                        _files[holder.Path] = null;
                    }
                    else
                    {
                        _notes.Add($"{holder.Path}: {consumed.Identifier.ValueText} is no longer used; the file holds more, so it is kept. Delete the class by hand.");
                    }
                }
            }

            var moved = container?.Members ?? [];
            var session = UsesSession() ? Session() : null;
            var lift = container is null ? Lift(start, statements, removed, program) : null;
            var events = Events(start, lift is null ? statements.Except(removed).ToList() : [], moved, session is not null, lift);
            if (events is not null && lift is not null)
            {
                // ADR 0231: the startup calls stay where they were in Application_Start, which Program.cs calls once.
                program.Startup.Clear();
                program.Startup.Add($"{global.Identifier.ValueText}.{start!.Identifier.ValueText}({(lift.Unity ? "unityContainer" : "")});");
                program.StartLifted = true;
                _notes.Add(lift.Note);
                if (global.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } startNamespace)
                {
                    program.Usings.Add(startNamespace.Name.ToString());
                }
            }

            _files["Program.cs"] = Program(program, webApi, container, session, events, Forms());
            Views(program.Bundles, bundlesLeft);
            if (areas is not null)
            {
                ApplyAreas(areas);
            }

            Global(start, statements, removed, moved, events);
            if (container is not null)
            {
                ContainerNotes(container);
                ExternalContainer(container);
            }

            if (_unity is not null)
            {
                UnityFiles();
            }

            DropUsingsOfDeletedNamespaces();
            return new ProjectChanges(_files, _notes);
        }

        private void Global(MethodDeclarationSyntax? start, List<StatementSyntax> statements, List<StatementSyntax> removed, List<MemberDeclarationSyntax> moved, RequestEvents? events)
        {
            if (events is not null)
            {
                var edits = removed.Select(s => (WholeLine(globalSource.Content, s), ""))
                    .Concat(moved.Select(m => (MemberSpan(globalSource.Content, m), "")))
                    .Concat(_unity?.GlobalEdits ?? [])
                    .ToList();
                _files[globalSource.Path] = StaticClass(events, start, edits);
                return;
            }

            var leftStatements = statements.Except(removed).ToList();
            var otherMembers = global.Members.Where(m => m != start && !moved.Contains(m)).ToList();
            var otherTypes = globalSource.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count() > 1;
            if (leftStatements.Count == 0 && otherMembers.Count == 0 && !otherTypes)
            {
                _files[globalSource.Path] = null;
                var markup = globalSource.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? globalSource.Path[..^3] : null;
                if (markup is not null && project.Files.ContainsKey(markup))
                {
                    _files[markup] = null;
                }

                return;
            }

            if (removed.Count > 0 || moved.Count > 0)
            {
                var content = globalSource.Content;
                var builder = new StringBuilder(content);
                var spans = removed.Select(s => (Span: WholeLine(content, s), Text: "")).Concat(moved.Select(m => (Span: MemberSpan(content, m), Text: "")))
                    .Concat(_unity?.GlobalEdits ?? []);
                foreach (var (span, text) in spans.OrderByDescending(s => s.Span.Start))
                {
                    builder.Remove(span.Start, span.Length).Insert(span.Start, text);
                }

                _files[globalSource.Path] = WithoutDeadUsings(builder.ToString());
            }

            var left = leftStatements.Select(s => $"`{s.ToString().Split('\n')[0].Trim()}`")
                .Concat(otherMembers.Select(Describe))
                .ToList();
            _notes.Add($"{globalSource.Path} still holds {string.Join(", ", left)}. Move each to Program.cs (services, middleware, "
                       + "UseExceptionHandler) by hand, then delete Global.asax and Global.asax.cs (see the global-asax-to-program recipe).");
        }

        /// <summary>
        /// The JSON casing and XML answers the Web API method set up, read from the whole method whether or not it
        /// translates: a method left for a message handler still decides what the app sent.
        /// </summary>
        private void Formatters(MethodDeclarationSyntax method, Source source, Translated program)
        {
            var parameter = method.ParameterList.Parameters[0].Identifier.ValueText;
            foreach (var statement in method.Body?.Statements ?? [])
            {
                var text = Regex.Replace(statement.ToString(), @"\s+", "");
                if (text.Contains("CamelCasePropertyNamesContractResolver", StringComparison.Ordinal)
                    || text.Contains("CamelCaseNamingStrategy", StringComparison.Ordinal))
                {
                    program.CamelCase = true;
                }
                else if (text == $"{parameter}.Formatters.Remove({parameter}.Formatters.XmlFormatter);")
                {
                    program.XmlRemoved = true;
                }
                else if (text.Contains("Formatter", StringComparison.Ordinal) || text.Contains("SerializerSettings", StringComparison.Ordinal))
                {
                    _notes.Add($"{source.Path}: line {Line(statement)}: `{statement.ToString().Split('\n')[0].Trim()}` changes how Web API "
                               + "wrote responses; Program.cs does not carry it. Set the same in AddJsonOptions by hand (see the "
                               + "json-casing-and-dates recipe).");
                }
            }
        }

        private static string Describe(MemberDeclarationSyntax member) => member switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            FieldDeclarationSyntax f => "field " + string.Join(", ", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            PropertyDeclarationSyntax p => "property " + p.Identifier.ValueText,
            _ => member.Kind().ToString(),
        };

        /// <summary>
        /// The <c>CurrentHttpContext</c> classes <c>httpcontext-current-accessor</c> wrote, in this project's static code or
        /// in the libraries it references (ADR 0096, 0113), qualified by their namespaces: each needs the app's accessor.
        /// </summary>
        private List<string> CurrentHttpContextHolders() =>
        [
            .. project.Files.Concat(project.References.SelectMany(r => r.Files))
                .Where(f => f.Key.EndsWith("CurrentHttpContext.cs", StringComparison.Ordinal) && f.Value.Contains("public static class CurrentHttpContext", StringComparison.Ordinal))
                .SelectMany(f => CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                .Where(c => c.Identifier.ValueText == "CurrentHttpContext" && c.Modifiers.Any(SyntaxKind.StaticKeyword)
                            && c.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "Configure"))
                .Select(c => c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns ? $"{ns.Name}.CurrentHttpContext" : "CurrentHttpContext")
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

        private bool HasAreas() => sources.Any(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Any(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "AreaRegistration"));

        private static bool IsRegisterAllAreas(InvocationExpressionSyntax call) =>
            call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RegisterAllAreas", Expression: var on }
            && SimpleName(on) == "AreaRegistration";

        /// <summary>The App_Start method a call in Application_Start runs, by the collection it takes.</summary>
        private (string Kind, MethodDeclarationSyntax Method, Source Source)? ConfigMethod(InvocationExpressionSyntax call)
        {
            ExpressionSyntax? reference = call.Expression switch
            {
                // GlobalConfiguration.Configure(WebApiConfig.Register)
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Configure", Expression: var on } when SimpleName(on) == "GlobalConfiguration"
                    && call.ArgumentList.Arguments is [var argument] => argument.Expression,
                MemberAccessExpressionSyntax access => access,
                _ => null,
            };
            if (reference is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var methodName, Expression: var typeExpression })
            {
                return null;
            }

            var typeName = SimpleName(typeExpression);
            foreach (var source in sources)
            {
                foreach (var type in source.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == typeName))
                {
                    var method = type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m =>
                        m.Identifier.ValueText == methodName && m.Modifiers.Any(SyntaxKind.StaticKeyword) && m.ParameterList.Parameters.Count == 1);
                    var kind = method?.ParameterList.Parameters[0].Type is { } parameterType ? SimpleName(parameterType) : null;
                    if (method is not null && kind is "GlobalFilterCollection" or "RouteCollection" or "HttpConfiguration" or "BundleCollection")
                    {
                        return (kind!, method, source);
                    }
                }
            }

            return null;
        }

        private Translated TranslateMethod(string kind, MethodDeclarationSyntax method)
        {
            var result = new Translated();
            var parameter = method.ParameterList.Parameters[0].Identifier.ValueText;
            var statements = method.Body?.Statements.ToList() ?? [];
            if (method.Body is null)
            {
                result.Problems.Add("an expression-bodied method");
            }

            if (kind == "BundleCollection")
            {
                // ADR 0179: a first FileSetOrderList.Clear() turns DefaultBundleOrderer's file sets off for every bundle:
                // each is served as listed, as with an identity orderer (DragonBundles ADR 0018).
                _fileSetsCleared = statements.Count > 0 && IsFileSetsClear(statements[0], parameter);
                BundleStatements(_fileSetsCleared ? statements.Skip(1).ToList() : statements, parameter, method, result);
            }

            foreach (var statement in kind == "BundleCollection" ? [] : statements)
            {

                var ok = kind switch
                {
                    "GlobalFilterCollection" => Filter(statement, parameter, result),
                    // ADR 0178: Clear() as the first statement, with no areas registered before it, empties a table that is
                    // already empty.
                    "RouteCollection" when statement == statements[0] && IsClear(statement, parameter) && !HasAreas() => true,
                    "RouteCollection" => Route(statement, parameter, UniqueControllerNames(), result),
                    _ => WebApi(statement, parameter, result),
                };
                if (!ok)
                {
                    result.Problems.Add($"line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}`");
                }
            }

            if (kind == "BundleCollection")
            {
                BundleMethodChecks(method, result);

                // Without UseCdn, System.Web ignored a CDN path and rendered the bundle as usual.
                if (!result.UseCdn)
                {
                    for (var i = 0; i < result.Bundles.Count; i++)
                    {
                        result.Bundles[i] = result.Bundles[i] with { Cdn = null, CdnFallback = null };
                    }
                }
            }

            if (kind is "GlobalFilterCollection" or "HttpConfiguration" && result.Filters.Count > 0)
            {
                var file = (CompilationUnitSyntax)method.SyntaxTree.GetRoot();
                foreach (var directive in file.Usings.Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)))
                {
                    var name = directive.Name?.ToString() ?? "";
                    if (!name.StartsWith("System.Web", StringComparison.Ordinal) && name != "System")
                    {
                        result.Usings.Add(name);
                    }
                }

                if (method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns)
                {
                    result.Usings.Add(ns.Name.ToString());
                }
            }

            return result;
        }

        private bool Filter(StatementSyntax statement, string parameter, Translated result)
        {
            if (statement is not ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: IdentifierNameSyntax target },
                        ArgumentList.Arguments: [{ Expression: ObjectCreationExpressionSyntax creation }],
                    },
                } || target.Identifier.ValueText != parameter)
            {
                return false;
            }

            switch (SimpleName(creation.Type))
            {
                case "HandleErrorAttribute" or "HandleError" when creation.ArgumentList is null or { Arguments.Count: 0 } && creation.Initializer is null:
                    // MVC 5's: with custom errors on for the request, Views/Shared/Error with a 500, the exception handled (ADR 0192).
                    result.Filters.Add("options.Filters.Add(new MvcHandleError());");
                    result.HandleError = true;
                    return true;
                case "HandleErrorAttribute" or "HandleError":
                    result.Notes.Add($"line {Line(statement)}: HandleErrorAttribute with a View, Master or ExceptionType is dropped. With custom "
                                     + "errors on, MVC 5 answered the exceptions it named with that view and a 500; translate it as MvcHandleError "
                                     + "is for the plain attribute (ADR 0192).");
                    return true;
                case "AuthorizeAttribute" or "Authorize" when creation.ArgumentList is null or { Arguments.Count: 0 } && creation.Initializer is null:
                    result.Filters.Add("options.Filters.Add(new AuthorizeFilter());");
                    result.AuthorizeFilter = true;
                    return true;
                default:
                    result.Filters.Add($"options.Filters.Add({creation});");
                    return true;
            }
        }

        /// <summary>MVC 5 and Web API's own static registries: a method that sets one is setup to translate, not to move.</summary>
        private static readonly HashSet<string> PipelineRegistries = new(StringComparer.Ordinal)
        {
            "DependencyResolver", "GlobalConfiguration", "RouteTable", "GlobalFilters", "BundleTable", "ControllerBuilder",
            "ViewEngines", "ModelBinders", "ModelBinderProviders", "ModelValidatorProviders", "ModelMetadataProviders",
            "ValueProviderFactories", "AreaRegistration", "FilterProviders", "AntiForgeryConfig",
        };

        /// <summary>
        /// The namespace of the class a call like <c>LogConfig.ConfigureLogging()</c> names, when it is one class of the
        /// project (not nested) with a static, parameterless, non-generic <c>void</c> method of that name that sets none of
        /// MVC's or Web API's registries; otherwise null.
        /// </summary>
        private string? StartupCall(InvocationExpressionSyntax call)
        {
            if (call is not { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax type, Name: IdentifierNameSyntax method }, ArgumentList.Arguments.Count: 0 })
            {
                return null;
            }

            var classes = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                .Where(c => c.Identifier.ValueText == type.Identifier.ValueText)
                .ToList();
            if (classes is not [var declared] || declared.Parent is TypeDeclarationSyntax
                || declared.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == method.Identifier.ValueText
                    && m.Modifiers.Any(SyntaxKind.StaticKeyword) && m.ParameterList.Parameters.Count == 0 && m.TypeParameterList is null
                    && m.ReturnType.ToString() == "void") is not { } target
                // Setup of MVC or Web API itself needs translating, not moving: an Autofac config that sets the resolver.
                || target.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => PipelineRegistries.Contains(i.Identifier.ValueText)))
            {
                return null;
            }

            return declared.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() ?? "";
        }

        /// <summary>No two controllers share a class name, so a route's <c>namespaces</c> chose nothing.</summary>
        private bool UniqueControllerNames()
        {
            var names = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                .Where(c => c.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal))
                .Select(c => c.Identifier.ValueText)
                .ToList();
            return names.Count == names.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        private static bool IsClear(StatementSyntax statement, string parameter) =>
            statement is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Clear", Expression: IdentifierNameSyntax target },
                    ArgumentList.Arguments.Count: 0,
                },
            } && target.Identifier.ValueText == parameter;

        private static bool Route(StatementSyntax statement, string parameter, bool uniqueControllers, Translated result)
        {
            if (statement is not ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var method, Expression: IdentifierNameSyntax target },
                    } call,
                } || target.Identifier.ValueText != parameter)
            {
                return false;
            }

            switch (method)
            {
                case "IgnoreRoute":
                    return (call.ArgumentList.Arguments is [{ Expression: LiteralExpressionSyntax literal }]
                            && literal.Token.ValueText == StandardIgnoreRoute)
                           || IsStaticFileIgnoreRoute(call);
                case "MapMvcAttributeRoutes" when call.ArgumentList.Arguments.Count == 0:
                    result.MapControllers = true;
                    return true;
                case "MapRoute":
                    if (MapRoute(call, uniqueControllers) is not { } route)
                    {
                        return false;
                    }

                    result.Routes.Add(route);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// <c>MapRoute</c> as <c>app.MapControllerRoute</c>, or as <c>app.MapAreaControllerRoute</c> for an
        /// <paramref name="area"/>; null when an argument is not a literal it can carry.
        /// </summary>
        private static string? MapRoute(InvocationExpressionSyntax call, bool uniqueControllers, string? area = null)
        {
            string[] positions = ["name", "url", "defaults", "constraints", "namespaces"];
            var arguments = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            var index = 0;
            foreach (var argument in call.ArgumentList.Arguments)
            {
                var key = argument.NameColon?.Name.Identifier.ValueText ?? (index < positions.Length ? positions[index] : "?");
                index++;
                arguments[key] = argument.Expression;
            }

            // namespaces told MVC 5 which of two same-named controllers to use; with unique names it chose nothing. In an
            // area it also decided which controllers belong to the area, which [Area] says now, so it is never dropped there.
            if (arguments.ContainsKey("?") || (arguments.ContainsKey("namespaces") && (!uniqueControllers || area is not null))
                || !arguments.TryGetValue("name", out var nameExpression) || Literal(nameExpression) is not { } name
                || !arguments.TryGetValue("url", out var urlExpression) || Literal(urlExpression) is not { } url)
            {
                return null;
            }

            var defaults = new Dictionary<string, (string? Value, bool Optional)>(StringComparer.OrdinalIgnoreCase);
            var defaultOrder = new List<string>();
            if (arguments.TryGetValue("defaults", out var defaultsExpression))
            {
                if (defaultsExpression is not AnonymousObjectCreationExpressionSyntax anonymous)
                {
                    return null;
                }

                foreach (var member in anonymous.Initializers)
                {
                    if (member.NameEquals is null)
                    {
                        return null;
                    }

                    var key = member.NameEquals.Name.Identifier.ValueText;
                    if (member.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Optional", Expression: var on } && SimpleName(on) == "UrlParameter")
                    {
                        defaults[key] = (null, true);
                    }
                    else if (RouteValue(member.Expression) is { } value)
                    {
                        // "" (or String.Empty) was the MVC 1 template's way to make a parameter optional.
                        defaults[key] = value.Length == 0 ? (null, true) : (value, false);
                    }
                    else
                    {
                        return null;
                    }

                    defaultOrder.Add(key);
                }
            }

            string? constraints = null;
            if (arguments.TryGetValue("constraints", out var constraintsExpression))
            {
                if (constraintsExpression is not AnonymousObjectCreationExpressionSyntax anonymous
                    || anonymous.Initializers.Any(i => i.NameEquals is null || (Literal(i.Expression) is null && HttpMethods(i.Expression) is null)))
                {
                    return null;
                }

                // System.Web matched a string constraint as ^(value)$; ASP.NET Core's regex constraint is not anchored.
                // HttpMethodConstraint becomes HttpMethodRouteConstraint, which conventional routes honour on .NET 10 (ADR 0158).
                constraints = "new { " + string.Join(", ", anonymous.Initializers.Select(i =>
                    $"{i.NameEquals!.Name.Identifier.ValueText} = " + (Literal(i.Expression) is { } pattern
                        ? Quote("^(" + pattern + ")$")
                        : $"new {HttpMethodRouteConstraint}({string.Join(", ", HttpMethods(i.Expression)!.Select(Quote))})"))) + " }";
            }

            var inUrl = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pattern = UrlParameter().Replace(url, match =>
            {
                var parameterName = match.Groups["name"].Value;
                inUrl.Add(parameterName);
                if (!defaults.TryGetValue(parameterName, out var value))
                {
                    return match.Value;
                }

                // A catch-all is optional already, and ASP.NET Core rejects "{*name?}".
                var star = match.Groups["star"].Value;
                return value.Optional ? (star.Length > 0 ? match.Value : $"{{{parameterName}?}}") : $"{{{star}{parameterName}={value.Value}}}";
            });

            // A default for a URL parameter cannot contain characters a pattern would read as syntax.
            if (defaults.Where(d => inUrl.Contains(d.Key)).Any(d => d.Value.Value is { } v && v.IndexOfAny(['{', '}', '/', '?', '=']) >= 0))
            {
                return null;
            }

            var lines = new List<string> { $"name: {Quote(name)}" };
            if (area is not null)
            {
                lines.Add($"areaName: {Quote(area)}");
            }

            lines.Add($"pattern: {Quote(pattern)}");
            var extra = defaultOrder.Where(k => !inUrl.Contains(k)).ToList();
            if (extra.Count > 0)
            {
                if (extra.Any(k => defaults[k].Optional))
                {
                    return null;
                }

                lines.Add($"defaults: new {{ {string.Join(", ", extra.Select(k => $"{k} = {Quote(defaults[k].Value!)}"))} }}");
            }

            if (constraints is not null)
            {
                lines.Add($"constraints: {constraints}");
            }

            return (area is null ? "app.MapControllerRoute" : "app.MapAreaControllerRoute") + "(\n    " + string.Join(",\n    ", lines) + ");";
        }

        private bool WebApi(StatementSyntax statement, string parameter, Translated result)
        {
            if (statement is not ExpressionStatementSyntax { Expression: var expression })
            {
                return false;
            }

            var text = Regex.Replace(expression.ToString(), @"\s+", "");
            var p = parameter;
            if (text == $"{p}.MapHttpAttributeRoutes()")
            {
                result.MapControllers = true;
                return true;
            }

            if (text.StartsWith($"{p}.Routes.MapHttpRoute(", StringComparison.Ordinal))
            {
                // Translated only once webapi2-controllers has put this route on every controller.
                if (!WebApiRoutesOnControllers())
                {
                    return false;
                }

                result.MapControllers = true;
                return true;
            }

            if (text == $"{p}.Formatters.JsonFormatter.SerializerSettings.ContractResolver=newCamelCasePropertyNamesContractResolver()")
            {
                result.CamelCase = true;
                return true;
            }

            if (text == $"{p}.Formatters.Remove({p}.Formatters.XmlFormatter)")
            {
                result.XmlRemoved = true;
                return true;
            }

            // ADR 0115: ASP.NET Core has no message handlers; the owner chose a note over a rewrite.
            if (expression is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Add",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MessageHandlers", Expression: IdentifierNameSyntax handlers },
                    },
                    ArgumentList.Arguments: [{ Expression: ObjectCreationExpressionSyntax handler }],
                } && handlers.Identifier.ValueText == p)
            {
                result.Notes.Add($"line {Line(statement)}: the message handler {handler.Type} no longer runs: ASP.NET Core has no message "
                                 + "handlers. Rewrite it as middleware by hand, setting response headers in Response.OnStarting (see the "
                                 + "webapi2-to-controllers recipe).");
                return true;
            }

            // An exception filter webapi2-controllers turned into MVC's (ADR 0115).
            if (expression is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Add",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Filters", Expression: IdentifierNameSyntax filters },
                    },
                    ArgumentList.Arguments: [{ Expression: ObjectCreationExpressionSyntax filter }],
                } && filters.Identifier.ValueText == p
                && IsMvcExceptionFilter(SimpleName(filter.Type)))
            {
                result.Filters.Add($"options.Filters.Add({filter});");
                return true;
            }

            return false;
        }

        /// <summary>A project class that derives from MVC's <c>ExceptionFilterAttribute</c>, not Web API's.</summary>
        private bool IsMvcExceptionFilter(string name) => sources.Any(s =>
            s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(c => c.Identifier.ValueText == name
                && c.BaseList?.Types.FirstOrDefault()?.Type is { } b
                && (b.ToString() == "Microsoft.AspNetCore.Mvc.Filters.ExceptionFilterAttribute"
                    || SimpleName(b) == "ExceptionFilterAttribute"
                       && s.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == "Microsoft.AspNetCore.Mvc.Filters")
                       && !s.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == "System.Web.Http.Filters"))));

        /// <summary>
        /// Whether <c>webapi2-controllers</c> has put every <c>MapHttpRoute</c> template on the controllers (ADR 0075, 0114):
        /// the templates are ones it can, and no Web API controller is left.
        /// </summary>
        private bool WebApiRoutesOnControllers() => WebApiRoutes.Read(sources.Select(s => s.Root)).Problem is null && !WebApiControllersLeft();

        private bool WebApiControllersLeft() => sources.Any(s =>
            s.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == "System.Web.Http")
            && s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Any(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "ApiController"));

        private static void Merge(Translated into, Translated from)
        {
            into.Filters.AddRange(from.Filters);
            into.Routes.AddRange(from.Routes);
            into.Usings.UnionWith(from.Usings);
            into.MapControllers |= from.MapControllers;
            into.CamelCase |= from.CamelCase;
            into.XmlRemoved |= from.XmlRemoved;
            into.AuthorizeFilter |= from.AuthorizeFilter;
            into.HandleError |= from.HandleError;
            into.Bundles.AddRange(from.Bundles);
        }

        private bool UsesSession() =>
            UsesTempData()
            || project.Files.Any(f => (IsSource(f.Key) || f.Key.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
                                      && (f.Value.Contains("Session[", StringComparison.Ordinal) || f.Value.Contains(".Session.", StringComparison.Ordinal)));

        /// <summary>Code or a view reads or writes TempData, which MVC 5 kept in session.</summary>
        private bool UsesTempData() =>
            project.Files.Any(f => (IsSource(f.Key) || f.Key.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
                                   && f.Value.Contains("TempData", StringComparison.Ordinal));

        private string Program(Translated translated, bool webApi, ContainerSetup? container, SessionSetup? session, RequestEvents? events, FormsSetup? forms)
        {
            _notes.AddRange(translated.Notes);

            var mvc = project.Files.Keys.Any(p => p.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
                      || sources.Any(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                          .Any(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "Controller"));
            var authorize = translated.AuthorizeFilter
                            || sources.Any(s => s.Root.DescendantNodes().OfType<AttributeSyntax>().Any(a => SimpleName(a.Name) is "Authorize" or "AuthorizeAttribute"));
            var staticFiles = project.Files.Keys.Any(p => p.StartsWith("wwwroot/", StringComparison.Ordinal));
            var mapControllers = translated.MapControllers || (!mvc && webApi);

            // ADR 0129: MVC 5 Json() wrote dates as "\/Date(ms)\/". Web API wrote ISO 8601 through Json.NET, and both share one
            // System.Text.Json setting now, so the converter goes in only when no Web API controller shares it.
            var mvcJson = mvc && sources.Any(s => s.Root.DescendantNodes().Any(n => n switch
            {
                InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Json" } } => true,
                ObjectCreationExpressionSyntax c => SimpleName(c.Type) == "JsonResult",
                _ => false,
            }));
            var apiControllers = webApi || sources.Any(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Any(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "ApiController"));
            var mvcDates = mvcJson && !apiControllers && !translated.CamelCase;

            // ADR 0130: MVC 5 sent X-Frame-Options: SAMEORIGIN with every page that rendered @Html.AntiForgeryToken();
            // ASP.NET Core sends it only with a new token cookie.
            var antiforgeryFrames = mvc
                && project.Files.Any(f => f.Key.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
                                          && f.Value.Contains("Html.AntiForgeryToken()", StringComparison.Ordinal))
                && !sources.Any(s => Regex.IsMatch(s.Content, @"AntiForgeryConfig\s*\.\s*SuppressXFrameOptionsHeader\s*=\s*true"));

            // ADR 0133: forms rendered as MVC 5's HTML helpers rendered them.
            var views = mvc && project.Files.Keys.Any(p => p.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase));
            var clientValidationOff = views && ClientValidationOff();

            var usings = new SortedSet<string>(StringComparer.Ordinal)
            {
                "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Http", "Microsoft.Extensions.DependencyInjection",
                "Microsoft.Extensions.Hosting", "System.Threading.Tasks",
            };
            if (translated.Filters.Count > 0)
            {
                usings.Add("Microsoft.AspNetCore.Mvc");
            }

            if (webApi && !mvc)
            {
                usings.Add("Microsoft.AspNetCore.Mvc.Formatters");
            }

            if (mvcDates)
            {
                usings.UnionWith(["System", "System.Text.Json", "System.Text.Json.Serialization"]);
            }

            if (mvc)
            {
                usings.UnionWith(["System", "System.ComponentModel", "System.Globalization", "System.Linq", "Microsoft.AspNetCore.Mvc",
                    "Microsoft.AspNetCore.Mvc.Controllers", "Microsoft.AspNetCore.Mvc.Filters", "Microsoft.AspNetCore.Mvc.ModelBinding"]);
            }

            if (translated.HandleError)
            {
                usings.UnionWith(["System", "System.Net", "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Mvc",
                    "Microsoft.AspNetCore.Mvc.Filters", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"]);
            }

            if (antiforgeryFrames)
            {
                usings.UnionWith(["System.Linq", "System.Threading.Tasks", "Microsoft.AspNetCore.Antiforgery", "Microsoft.AspNetCore.Http",
                    "Microsoft.Extensions.DependencyInjection.Extensions", "Microsoft.Extensions.Options"]);
            }

            if (translated.AuthorizeFilter)
            {
                usings.Add("Microsoft.AspNetCore.Mvc.Authorization");
            }

            if (_unity is not null)
            {
                usings.UnionWith(["Unity", "Unity.Microsoft.DependencyInjection", "Microsoft.AspNetCore.Mvc.Filters", "Microsoft.Extensions.DependencyInjection"]);
                if (global.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } unityNs)
                {
                    usings.Add(unityNs.Name.ToString());
                }
            }

            if (views)
            {
                usings.Add("Microsoft.AspNetCore.Mvc.Rendering");
            }

            if (translated.Routes.Any(r => r.Contains($"new {HttpMethodRouteConstraint}(", StringComparison.Ordinal)))
            {
                usings.Add("Microsoft.AspNetCore.Routing.Constraints");
            }

            usings.UnionWith(translated.Usings);
            usings.UnionWith(container?.Usings ?? []);
            var accessors = CurrentHttpContextHolders();
            if (accessors.Count > 0)
            {
                usings.Add("Microsoft.AspNetCore.Http");
            }
            if (session?.TimeoutMinutes is not null)
            {
                usings.Add("System");
            }

            if (forms is not null)
            {
                usings.UnionWith(["System", "Microsoft.AspNetCore.Authentication.Cookies", "Microsoft.AspNetCore.Http"]);
            }

            var modules = ConfigModules();

            var dataDirectory = UsesDataDirectory();
            if (dataDirectory)
            {
                usings.UnionWith(["System", "System.IO"]);
            }

            var elmah = Elmah();
            if (elmah is not null)
            {
                usings.UnionWith(["ElmahCore", "ElmahCore.Mvc"]);
                if (elmah.XmlLogPath is not null)
                {
                    usings.Add("System.IO");
                }
                if (!elmah.RemoteAccess)
                {
                    usings.Add("System.Net");
                }

                if (elmah.ErrorMail is not null)
                {
                    usings.UnionWith(["ElmahCore.Mvc.Notifiers", "Microsoft.Extensions.Configuration"]);
                }

                _notes.AddRange(elmah.Notes);
            }

            if (events is not null && global.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } eventsNamespace)
            {
                usings.Add(eventsNamespace.Name.ToString());
            }
            if (translated.Bundles.Count > 0)
            {
                usings.Add("DragonBundles");
            }

            var text = new StringBuilder();
            text.AppendLine(Header + " from Global.asax and App_Start.");
            text.AppendLine("// Not finished: whatever Global.asax.cs still holds (such as session, request events or error handling) is not");
            text.AppendLine("// here yet. See the migration notes.");
            foreach (var name in usings)
            {
                text.AppendLine($"using {name};");
            }

            text.AppendLine();
            text.AppendLine("var builder = WebApplication.CreateBuilder(args);");
            text.AppendLine();
            if (container is not null)
            {
                text.AppendLine(ContainerRegistration(container, globalSource.Path));
            }

            if (_unity is not null)
            {
                text.AppendLine("// Unity stays the app's container (ADR 0229). Its registrations are added after Build(), by the setup");
                text.AppendLine("// Application_Start ran; Unity reads registrations made after the provider is built.");
                text.AppendLine("var unityContainer = new UnityContainer();");
                text.AppendLine("builder.Host.UseUnityServiceProvider(unityContainer);");
                text.AppendLine();
            }

            // ADR 0115: Web API had no plain-text formatter (a string went out as JSON) and wrote null as a 200 "null".
            // Only without MVC, whose string actions wrote text.
            var webApiFormatters = webApi && !mvc;
            text.Append(mvc ? "builder.Services.AddControllersWithViews(" : "builder.Services.AddControllers(");
            if (translated.Filters.Count > 0 || webApiFormatters || mvc)
            {
                text.AppendLine("options =>");
                text.AppendLine("{");
                foreach (var filter in translated.Filters)
                {
                    text.AppendLine("    " + filter);
                }

                if (mvc)
                {
                    text.AppendLine("    // A missing required parameter fails the request, as in MVC 5 (ADR 0191).");
                    text.AppendLine("    options.Filters.Add(new MvcRequiredParameters());");
                }

                if (webApiFormatters)
                {
                    text.AppendLine("    // As Web API wrote them: a string as JSON, null as a 200 \"null\".");
                    text.AppendLine("    options.OutputFormatters.RemoveType<StringOutputFormatter>();");
                    text.AppendLine("    options.OutputFormatters.RemoveType<HttpNoContentOutputFormatter>();");
                }

                text.Append('}');
            }

            text.Append(')');
            if (!translated.CamelCase)
            {
                // MVC 5 Json() and Web API's default formatter wrote property names as declared; System.Text.Json would camelCase them.
                text.AppendLine();
                text.AppendLine("    .AddJsonOptions(options =>");
                text.AppendLine("    {");
                text.AppendLine("        options.JsonSerializerOptions.PropertyNamingPolicy = null;");
                text.AppendLine("        options.JsonSerializerOptions.DictionaryKeyPolicy = null;");
                if (mvcDates)
                {
                    text.AppendLine("        options.JsonSerializerOptions.Converters.Add(new MvcJsonDateConverter());");
                }

                text.Append("    })");
            }

            if (views)
            {
                text.Append(ViewOptions(clientValidationOff));
            }

            if (mvc && session is not null && UsesTempData())
            {
                // MVC 5 kept TempData in session; ASP.NET Core's default keeps it in a cookie, sent through the browser.
                text.AppendLine();
                text.AppendLine("    // TempData in session, as MVC 5 kept it, not in a cookie.");
                text.Append("    .AddSessionStateTempDataProvider()");
            }

            if (_unity is not null)
            {
                // Unity creates the controllers, so their [Dependency] properties are set; ASP.NET Core's activator sets none.
                text.AppendLine();
                text.Append("    .AddControllersAsServices()");
            }

            text.AppendLine(";");
            if (_unity is not null)
            {
                text.AppendLine();
                text.AppendLine("// Filter attributes' [Dependency] properties, as Unity.Mvc's filter provider set them (ADR 0229).");
                text.AppendLine("builder.Services.AddSingleton<IFilterProvider>(new UnityFilterBuildUp(unityContainer));");
            }

            if (antiforgeryFrames)
            {
                text.AppendLine();
                text.Append(AntiforgeryServices);
            }

            if (translated.Bundles.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("builder.Services.AddBundling(options =>");
                text.AppendLine("{");
                text.AppendLine("    // Tags as Scripts.Render and Styles.Render wrote them: no integrity or data-bundle attributes.");
                text.AppendLine("    options.EmitIntegrity = false;");
                text.AppendLine("    options.EmitDataBundle = false;");
                text.AppendLine("    // No source map: System.Web.Optimization served none, so the site didn't publish its original scripts (ADR 0189).");
                text.AppendLine("    options.EmitSourceMaps = false;");
                if (SourceFolders(translated.Bundles) is not null)
                {
                    text.AppendLine("    // The bundle files are still in the project folder, not wwwroot: read them, and serve their folders, from there.");
                    text.AppendLine("    options.SourceRoot = \".\";");
                }

                text.AppendLine("});");
            }

            if (session is not null)
            {
                text.AppendLine();
                text.Append(SessionServices(session));
            }

            if (forms is not null)
            {
                text.AppendLine();
                text.Append(FormsServices(forms));
            }

            if (elmah is not null)
            {
                text.AppendLine();
                text.Append(ElmahServices(elmah));
            }

            if (accessors.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("// Static code reads the request through CurrentHttpContext, which was HttpContext.Current (ADR 0096, 0113).");
                text.AppendLine("builder.Services.AddHttpContextAccessor();");
            }
            else if (modules.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("// The Web.config modules below may read the request through their own CurrentHttpContext (ADR 0190).");
                text.AppendLine("builder.Services.AddHttpContextAccessor();");
            }

            text.AppendLine();
            text.AppendLine("var app = builder.Build();");
            text.AppendLine();
            if (dataDirectory)
            {
                text.AppendLine("// ASP.NET pointed |DataDirectory| in connection strings at App_Data; ASP.NET Core sets nothing.");
                text.AppendLine("AppDomain.CurrentDomain.SetData(\"DataDirectory\", Path.Combine(app.Environment.ContentRootPath, \"App_Data\"));");
                text.AppendLine();
            }

            foreach (var accessor in accessors)
            {
                text.AppendLine($"{accessor}.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());");
            }

            if (accessors.Count > 0)
            {
                text.AppendLine();
            }

            if (container is not null && AfterBuildCode(container, globalSource.Path) is { Length: > 0 } afterBuild)
            {
                text.AppendLine(afterBuild);
            }

            if (translated.Startup.Count > 0)
            {
                text.AppendLine(translated.StartLifted
                    ? "// The rest of Application_Start, once the app is built (ADR 0178, ADR 0231)."
                    : "// Application_Start's own setup, in its order (ADR 0178).");
                foreach (var statement in translated.Startup)
                {
                    text.AppendLine(statement);
                }

                text.AppendLine();
            }

            if (translated.HandleError)
            {
                // First, so it sees what every later step throws (ADR 0192).
                text.AppendLine("// With custom errors off for the request (Off, or RemoteOnly from the server itself), MVC 5 showed the detailed");
                text.AppendLine("// error page: ASP.NET Core's developer page shows the exception the same way (ADR 0192).");
                text.AppendLine("app.UseWhen(context => !MvcCustomErrors.Enabled(context), detailed => detailed.UseDeveloperExceptionPage());");
                text.AppendLine();
            }

            // EndRequest ran last for every request, after Application_Error too: outermost (ADR 0231).
            if (events?.EndRequest is not null)
            {
                text.AppendLine($"app.Use({global.Identifier.ValueText}.{events.EndRequest.Identifier.ValueText});");
                if (events.Error is null && events.BeginRequest is null)
                {
                    text.AppendLine();
                }
            }

            // Application_Error saw what Application_BeginRequest threw, so it goes first (ADR 0116).
            if (events?.Error is not null)
            {
                text.AppendLine($"app.Use({global.Identifier.ValueText}.{events.Error.Identifier.ValueText});");
                if (events.BeginRequest is null)
                {
                    text.AppendLine();
                }
            }

            if (events?.BeginRequest is not null)
            {
                text.AppendLine($"app.Use({global.Identifier.ValueText}.{events.BeginRequest.Identifier.ValueText});");
                text.AppendLine();
            }

            if (staticFiles)
            {
                text.AppendLine("app.UseStaticFiles();");
            }

            if (translated.Bundles.Count > 0)
            {
                if (staticFiles)
                {
                    text.AppendLine();
                }

                text.Append(UseBundling(translated.Bundles));
                text.AppendLine();
            }

            // ADR 0132: after static files and bundles, which IIS and System.Web.Optimization served with their own caching.
            if (staticFiles && translated.Bundles.Count == 0)
            {
                text.AppendLine();
            }

            if (modules.Count == 0)
            {
                text.Append(PrivateCacheControl);
                text.AppendLine();
            }

            text.AppendLine("app.UseRouting();");
            if (forms is not null)
            {
                text.AppendLine("app.UseAuthentication();");
            }

            if (modules.Count > 0)
            {
                // Where IIS ran them for a page: after authentication, before authorization (ADR 0100, ADR 0190).
                text.AppendLine("// Were Web.config <modules> (ADR 0190).");
                foreach (var module in modules)
                {
                    text.AppendLine($"app.UseMiddleware<{module}>();");
                }

                // After the modules: a response a module ends (a sign-on redirect) had no Cache-Control in System.Web (ADR 0191).
                text.AppendLine();
                text.Append(PrivateCacheControl);
                text.AppendLine();
            }

            if (authorize)
            {
                text.AppendLine("app.UseAuthorization();");
            }

            // After authentication and authorization, so its permission check sees the user (ElmahCoreEx's README).
            if (elmah is not null)
            {
                text.AppendLine("app.UseElmah();");
            }

            if (session is not null)
            {
                text.AppendLine("app.UseSession();");
                if (events?.SessionStart is not null)
                {
                    text.AppendLine($"app.Use({global.Identifier.ValueText}.{events.SessionStart.Identifier.ValueText});");
                }
            }

            // AcquireRequestState ran once the handler was chosen and its session there (ADR 0231).
            if (events?.AcquireRequestState is not null)
            {
                text.AppendLine($"app.Use({global.Identifier.ValueText}.{events.AcquireRequestState.Identifier.ValueText});");
            }

            foreach (var route in translated.Routes)
            {
                text.AppendLine();
                text.AppendLine(route);
            }

            if (mapControllers)
            {
                text.AppendLine();
                text.AppendLine("app.MapControllers();");
            }

            text.AppendLine();
            text.AppendLine("app.Run();");
            if (mvc)
            {
                text.AppendLine();
                text.Append(MvcRequiredParameters);
            }

            if (translated.HandleError)
            {
                text.AppendLine();
                text.Append(MvcHandleError);
            }

            if (mvcDates)
            {
                text.AppendLine();
                text.Append(MvcJsonDateConverter);
            }

            if (antiforgeryFrames)
            {
                text.AppendLine();
                text.Append(MvcAntiforgery);
                _notes.Add("Program.cs: MVC 5 sent X-Frame-Options: SAMEORIGIN with every page that rendered @Html.AntiForgeryToken(); "
                           + "ASP.NET Core sends it only when it issues a new token cookie. MvcAntiforgery sends it whenever a token is "
                           + "rendered (ADR 0130), which now includes the token ASP.NET Core adds on its own to a POST form.");
            }

            if (translated.Bundles.Count > 0)
            {
                BundleNotes(translated.Bundles);
            }

            if (forms is not null)
            {
                _notes.Add(FormsNote);
            }
            else if (authorize)
            {
                _notes.Add("Program.cs: the app uses [Authorize], so UseAuthorization is added, but no sign-in is configured: until an "
                           + "authentication scheme is (see the forms-auth-to-cookie-auth recipe), a request to a protected action fails.");
            }

            // With SourceRoot, UseBundling serves the bundle files' top-level folders and those their CSS url()s point into.
            var bundleFolders = translated.Bundles.Count > 0 ? SourceFolders(translated.Bundles) : null;
            if (!staticFiles && bundleFolders is null && project.Files.Keys.Any(IsStaticFile))
            {
                _notes.Add("Program.cs: static files are still at the project root, so they are not served: move them under wwwroot and "
                           + "add app.UseStaticFiles() (see the static-files-wwwroot recipe).");
            }
            else if (!staticFiles && bundleFolders is not null
                     && project.Files.Keys.Where(IsStaticFile).Select(p => p.Contains('/', StringComparison.Ordinal) ? p[..p.IndexOf('/')] : p)
                         .Distinct(StringComparer.Ordinal).Where(f => !bundleFolders.Contains(f)).ToList() is { Count: > 0 } unserved)
            {
                _notes.Add($"Program.cs: static files are still at the project root. UseBundling serves only {Translation.Folders(bundleFolders)} from there, "
                           + $"so {Translation.Folders(unserved)} {(unserved.Count > 1 ? "are" : "is")} not served: move them under wwwroot and add app.UseStaticFiles() "
                           + "(see the static-files-wwwroot recipe).");
            }

            if (events?.SessionStart is not null)
            {
                _notes.Add($"{globalSource.Path}: Session_Start stores its values as text now (ISession holds no objects), converted with the "
                           + "current culture as a view printed them. Code that read one back as another type must parse it.");
                if (forms is null && events.SessionStart.Body!.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == "User" && !IsMemberName(i)))
                {
                    _notes.Add($"{globalSource.Path}: Session_Start reads context.User for its User. MVC 5 had authenticated the request by then; "
                               + "here the signed-in user is there only once UseAuthentication runs before it in Program.cs "
                               + "(see the forms-auth-to-cookie-auth recipe). Until then every new session sees an anonymous user.");
                }
            }

            if (translated.CamelCase && mvc && sources.Any(s => s.Content.Contains("Json(", StringComparison.Ordinal)))
            {
                _notes.Add("Program.cs: Web API was set to camelCase JSON, so ASP.NET Core's camelCase default is kept, but MVC Json() results "
                           + "were PascalCase and are now camelCase. Choose per controller by hand (see the json-casing-and-dates recipe).");
            }

            if (mvcDates)
            {
                _notes.Add("Program.cs: MVC 5 Json() wrote dates as \"\\/Date(ms)\\/\"; MvcJsonDateConverter writes DateTime the same way, "
                           + "from the server's time zone as JavaScriptSerializer did, and reads that form or ISO 8601 (ADR 0129). "
                           + "DateTimeOffset is still written as ISO 8601, where JavaScriptSerializer wrote its properties as an object.");
            }
            else if (mvcJson && apiControllers && !translated.CamelCase)
            {
                _notes.Add("Program.cs: MVC 5 Json() wrote dates as \"/Date(ms)/\" and Web API wrote ISO 8601; both share one System.Text.Json "
                           + "setting now, so dates stay ISO 8601. If a client reads an MVC Json() date, pass that action's own "
                           + "JsonSerializerOptions with a converter (see the json-casing-and-dates recipe).");
            }
            else if (mvcJson)
            {
                _notes.Add("Program.cs: MVC 5 Json() wrote dates as \"/Date(ms)/\"; System.Text.Json writes ISO 8601. Add a converter if a "
                           + "client reads them (see the json-casing-and-dates recipe).");
            }

            if (events?.Error is not null)
            {
                _notes.Add($"{globalSource.Path}: Application_Error is middleware now, first in Program.cs, and rethrows as before (ADR 0116). "
                           + "It no longer sees 404s: System.Web raised an HttpException for an unknown URL, and ASP.NET Core just answers 404."
                           + (webApi ? " It now also sees exceptions from Web API controllers, which Web API turned into 500s before they reached "
                                       + "Application_Error." : ""));
            }

            if (webApi && !translated.XmlRemoved)
            {
                _notes.Add("Program.cs: Web API also answered XML to clients that asked for it; add AddXmlDataContractSerializerFormatters() "
                           + "and RespectBrowserAcceptHeader to keep that (see the webapi2-to-controllers recipe).");
            }

            // Environment.NewLine differs by OS; a codemod's output must not.
            return text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        private static bool IsStaticFile(string path) =>
            !path.StartsWith("wwwroot/", StringComparison.Ordinal)
            && !path.StartsWith("bin/", StringComparison.Ordinal) && !path.StartsWith("obj/", StringComparison.Ordinal)
            && Path.GetExtension(path).ToLowerInvariant() is ".css" or ".js" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".ico" or ".svg" or ".woff" or ".woff2";

        private static string? Literal(ExpressionSyntax expression) =>
            expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) ? literal.Token.ValueText : null;

        private static string Quote(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

        /// <summary>A route value: a string literal, or <c>String.Empty</c> as "".</summary>
        private static string? RouteValue(ExpressionSyntax expression) =>
            Literal(expression)
            ?? (expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty", Expression: var type }
                && type.ToString() is "string" or "String" or "System.String"
                    ? ""
                    : null);

        /// <summary>The methods of <c>new HttpMethodConstraint("GET", ...)</c> with string literal arguments, or null.</summary>
        private static List<string>? HttpMethods(ExpressionSyntax expression)
        {
            if (expression is not ObjectCreationExpressionSyntax { ArgumentList.Arguments: { Count: > 0 } arguments } creation
                || SimpleName(creation.Type) != "HttpMethodConstraint"
                || arguments.Any(a => a.NameColon is not null || Literal(a.Expression) is null))
            {
                return null;
            }

            return [.. arguments.Select(a => Literal(a.Expression)!)];
        }

        /// <summary>
        /// <c>IgnoreRoute("{*x}", new { x = @"(.*/)?favicon.ico(/.*)?" })</c>, or one whose constraint names an image file
        /// type (<c>apple-touch-icon-.*\.png(/.*)?</c>): kept static files away from MVC. ASP.NET Core has no IgnoreRoute;
        /// the static files middleware serves the file from <c>wwwroot</c>, and one it can't serve matches no controller
        /// and gets 404, as the ignored route did (ADR 0158, ADR 0178).
        /// </summary>
        private static bool IsStaticFileIgnoreRoute(InvocationExpressionSyntax call) =>
            call.ArgumentList.Arguments is [{ Expression: var url }, { Expression: AnonymousObjectCreationExpressionSyntax constraint }]
            && Literal(url) is { } pattern
            && CatchAll().Match(pattern) is { Success: true } catchAll
            && constraint.Initializers is [{ NameEquals.Name.Identifier.ValueText: var name, Expression: var regex }]
            && name == catchAll.Groups["name"].Value
            && Literal(regex) is { } value
            && (value.Contains("favicon.ico", StringComparison.OrdinalIgnoreCase) || StaticFileType().IsMatch(value));

        /// <summary>An image file extension in a route constraint's regex: <c>\.png</c> or <c>.png</c>, and the like.</summary>
        [GeneratedRegex(@"\\?\.(png|ico|gif|jpe?g|svg|webp)\b", RegexOptions.IgnoreCase)]
        private static partial Regex StaticFileType();

        /// <summary>The node's whole line, line break included, when nothing else is on it; otherwise just the node.</summary>
        private static TextSpan WholeLine(string content, SyntaxNode node)
        {
            var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
            if (!string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]))
            {
                return node.Span;
            }

            var end = node.Span.End;
            while (end < content.Length && content[end] is ' ' or '\t' or '\r')
            {
                end++;
            }

            return end < content.Length && content[end] == '\n' ? TextSpan.FromBounds(lineStart, end + 1) : node.Span;
        }
    }
}
