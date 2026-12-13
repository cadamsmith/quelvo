using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>How <c>Web.config</c>'s <c>&lt;sessionState&gt;</c> becomes ASP.NET Core session (ADR 0080).</summary>
internal sealed record SessionSetup(string CookieName, int? TimeoutMinutes);

/// <summary>
/// The global class once only static members and request events are left in it: a static class whose
/// <c>Application_BeginRequest</c> and <c>Session_Start</c> are middleware (ADR 0080).
/// </summary>
internal sealed class RequestEvents
{
    public MethodDeclarationSyntax? BeginRequest { get; init; }

    public MethodDeclarationSyntax? SessionStart { get; init; }

    /// <summary><c>Application_Error</c>: a middleware that sees every unhandled exception and rethrows it (ADR 0116).</summary>
    public MethodDeclarationSyntax? Error { get; init; }

    /// <summary><c>Application_AcquireRequestState</c>: a middleware after session (ADR 0231).</summary>
    public MethodDeclarationSyntax? AcquireRequestState { get; init; }

    /// <summary><c>Application_EndRequest</c>: a middleware that runs it after the rest of the request, in a finally (ADR 0231).</summary>
    public MethodDeclarationSyntax? EndRequest { get; init; }

    /// <summary>What <c>Application_Start</c> still does, as a static method Program.cs calls (ADR 0231).</summary>
    public StartLift? Start { get; init; }

    /// <summary>A handler reads <c>HasSession(context)</c>, written into the class (ADR 0231).</summary>
    public bool HasSession { get; set; }

    /// <summary><c>Application_Error</c> showed an error page itself: its middleware ends the error (ADR 0231).</summary>
    public bool ErrorPage { get; set; }

    /// <summary>Each handler's new text, member indentation and comments included.</summary>
    public Dictionary<MethodDeclarationSyntax, string> Handlers { get; } = [];
}

public sealed partial class GlobalAsaxProgramCodemod
{
    /// <summary><c>HttpApplication</c> members a handler can reach unqualified; none has a static counterpart.</summary>
    private static readonly HashSet<string> ApplicationMembers = new(StringComparer.Ordinal)
    {
        "User", "Request", "Response", "Server", "Context", "Application", "Session", "Modules", "Site", "Events",
        "CompleteRequest", "GetVaryByCustomString",
    };

    private sealed partial class Translation
    {
        /// <summary>
        /// The session <c>Web.config</c> configures when it is in-process (the default), or null with a note for any other
        /// mode, or cookieless session, which ASP.NET Core does not have in the same form.
        /// </summary>
        private SessionSetup? Session()
        {
            var config = project.Files.FirstOrDefault(f => string.Equals(f.Key, "Web.config", StringComparison.OrdinalIgnoreCase));
            XElement? state = null;
            if (config.Value is { } text)
            {
                try
                {
                    // By local name: an old Web.config may put <configuration> in the .NetConfiguration/v2.0 namespace.
                    state = XDocument.Parse(text).Root?.Elements().Where(e => e.Name.LocalName == "system.web")
                        .Elements().FirstOrDefault(e => e.Name.LocalName == "sessionState");
                }
                catch (XmlException)
                {
                    state = null;
                }
            }

            var mode = state?.Attribute("mode")?.Value ?? "InProc";
            var cookieless = state?.Attribute("cookieless")?.Value;
            if (!string.Equals(mode, "InProc", StringComparison.OrdinalIgnoreCase)
                || cookieless is not null && !string.Equals(cookieless, "false", StringComparison.OrdinalIgnoreCase) && !string.Equals(cookieless, "UseCookies", StringComparison.OrdinalIgnoreCase))
            {
                _notes.Add($"Program.cs: the app uses session state, but Web.config sets <sessionState mode=\"{mode}\""
                           + (cookieless is null ? "" : $" cookieless=\"{cookieless}\"") + ">, so no AddSession or UseSession is added: until they "
                           + "are, a session read throws. Add them with a distributed cache for that store by hand.");
                return null;
            }

            int? timeout = int.TryParse(state?.Attribute("timeout")?.Value, out var minutes) && minutes != 20 ? minutes : null;
            return new SessionSetup(state?.Attribute("cookieName")?.Value ?? "ASP.NET_SessionId", timeout);
        }

        /// <summary>
        /// The request events as middleware, when the global class can become a static class: every member left is static or a
        /// handler this translates, and <c>Application_Start</c> has nothing left. Otherwise null, with a note per handler
        /// that stopped it (the "still holds" note lists the rest).
        /// </summary>
        private RequestEvents? Events(MethodDeclarationSyntax? start, List<StatementSyntax> leftStatements, List<MemberDeclarationSyntax> moved, bool session, StartLift? lift)
        {
            var left = global.Members.Where(m => m != start && !moved.Contains(m)).ToList();
            var methods = left.OfType<MethodDeclarationSyntax>().ToList();
            var begin = methods.FirstOrDefault(m => m.Identifier.ValueText == "Application_BeginRequest");
            var sessionStart = methods.FirstOrDefault(m => m.Identifier.ValueText == "Session_Start");
            var error = methods.FirstOrDefault(m => m.Identifier.ValueText == "Application_Error");
            var acquire = methods.FirstOrDefault(m => m.Identifier.ValueText == "Application_AcquireRequestState");
            var end = methods.FirstOrDefault(m => m.Identifier.ValueText == "Application_EndRequest");
            if (leftStatements.Count > 0 || begin is null && sessionStart is null && error is null && acquire is null && end is null && lift is null
                || global.Modifiers.Any(SyntaxKind.PartialKeyword) || global.Modifiers.Any(SyntaxKind.AbstractKeyword)
                || global.BaseList!.Types.Count > 1 || global.TypeParameterList is not null)
            {
                return null;
            }

            _madeStatic = lift?.MadeStatic ?? [];
            if (left.Any(m => m != begin && m != sessionStart && m != error && m != acquire && m != end && !IsStatic(m) && !_madeStatic.Contains(m)))
            {
                return null;
            }

            var events = new RequestEvents { BeginRequest = begin, SessionStart = sessionStart, Error = error, AcquireRequestState = acquire, EndRequest = end, Start = lift };
            var problems = new List<string>();
            foreach (var state in new[] { acquire, end }.OfType<MethodDeclarationSyntax>())
            {
                if (StateBody(state, session, problems, out var usesSession) is { } stateBody)
                {
                    events.Handlers[state] = StateMiddleware(state, stateBody, usesSession && session);
                    events.HasSession |= stateBody.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "HasSession" })
                                         || usesSession && session && state == acquire;
                }
            }

            if (events.HasSession && global.Members.Any(m => MemberNames(m).Contains("HasSession")))
            {
                problems.Add("the class has a member named HasSession, which the middleware would add");
            }

            if (error is not null && ErrorBody(error, problems) is { } errorBody)
            {
                events.Handlers[error] = _errorPage
                    ? ErrorPageMiddleware(error, errorBody.Body, errorBody.Exception)
                    : ErrorMiddleware(error, errorBody.Body, errorBody.Exception);
                events.ErrorPage = _errorPage;
            }

            if (begin is not null)
            {
                Handler(begin, problems, out var body);
                events.Handlers[begin] = Middleware(begin, body, false);
            }

            if (sessionStart is not null)
            {
                if (!session)
                {
                    problems.Add("Session_Start: the app's session is not set up in Program.cs");
                }

                var stores = SessionStores(sessionStart, problems);
                events.Handlers[sessionStart] = Middleware(sessionStart, stores, true);
            }

            if (problems.Count > 0)
            {
                _notes.Add($"{globalSource.Path}: the request events stay in {global.Identifier.ValueText}, because the codemod cannot "
                           + "make them middleware: " + string.Join("; ", problems) + " (see the global-asax-to-program recipe).");
                return null;
            }

            return events;
        }

        /// <summary>
        /// <c>Application_Error</c>'s statements for the middleware's catch block (ADR 0116), with the name the caught
        /// exception gets: <c>Server.GetLastError()</c> is that exception, <c>Request.RawUrl</c> and <c>Request.Url</c>
        /// read <c>context.Request</c>, and <c>HttpContext.Current</c> is <c>context</c>. Any other <c>HttpApplication</c>
        /// member (<c>Server.ClearError()</c>, <c>Response</c>, ...) stops it, since the response could not be the same.
        /// </summary>
        private (List<StatementSyntax> Body, string Exception)? ErrorBody(MethodDeclarationSyntax handler, List<string> problems)
        {
            var name = handler.Identifier.ValueText;
            if (handler.Body is null)
            {
                problems.Add($"{name} is not an instance void handler with a body");
                return null;
            }

            var declared = handler.Body.DescendantNodes().OfType<VariableDeclaratorSyntax>().Select(v => v.Identifier.ValueText)
                .Concat(handler.Body.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Select(v => v.Identifier.ValueText))
                .ToHashSet(StringComparer.Ordinal);
            var exception = new[] { "exception", "unhandled", "lastError" }.FirstOrDefault(n => !declared.Contains(n));
            if (exception is null)
            {
                problems.Add($"{name} declares every name the codemod would give the exception");
                return null;
            }

            var replacements = new Dictionary<SyntaxNode, string>();
            var page = ErrorPage(handler.Body);
            var dropped = new HashSet<SyntaxNode>();
            if (page is not null)
            {
                // ADR 0231: the error page it showed runs again through the app's pipeline; the response it cleared is cleared.
                dropped.UnionWith(page.Dropped);
                replacements[page.Execute] = $"await ReExecute(context, next, {page.RouteData});";
            }

            foreach (var node in handler.Body.DescendantNodes())
            {
                if (dropped.Any(d => d.Span.Contains(node.Span)) || page is not null && page.Execute.Span.Contains(node.Span))
                {
                    continue;
                }

                switch (node)
                {
                    case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetLastError", Expression: IdentifierNameSyntax { Identifier.ValueText: "Server" } }, ArgumentList.Arguments.Count: 0 }:
                        replacements[node] = exception;
                        break;
                    case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Clear", Expression: IdentifierNameSyntax { Identifier.ValueText: "Response" } }, ArgumentList.Arguments.Count: 0 }
                        when page is not null:
                        replacements[node] = "context.Response.Clear()";
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RawUrl", Expression: IdentifierNameSyntax { Identifier.ValueText: "Request" } }:
                        replacements[node] = "context.Request.GetEncodedPathAndQuery()";
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Url", Expression: IdentifierNameSyntax { Identifier.ValueText: "Request" } }:
                        replacements[node] = "new Uri(context.Request.GetEncodedUrl())";
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } when SimpleName(on) == "HttpContext":
                        replacements[node] = "context";
                        break;
                }
            }

            // The checks of any handler, outside what is replaced: the rest must not reach the application.
            var before = problems.Count;
            Handler(handler, problems, out _, skipped: [.. replacements.Keys.Concat(dropped).Select(k => k.Span)]);
            if (problems.Count > before)
            {
                return null;
            }

            var remove = new SyntaxAnnotation("quelvo-dropped");
            var rewritten = handler.Body.ReplaceNodes(replacements.Keys.Concat(dropped), (original, _) =>
                dropped.Contains(original) ? original.WithAdditionalAnnotations(remove)
                : original is StatementSyntax ? SyntaxFactory.ParseStatement(replacements[original]).WithTriviaFrom(original)
                : SyntaxFactory.ParseExpression(replacements[original]).WithTriviaFrom(original));
            rewritten = rewritten.RemoveNodes(rewritten.GetAnnotatedNodes(remove), SyntaxRemoveOptions.KeepNoTrivia)!;
            _errorPage = page is not null;
            return ([.. rewritten.Statements], exception);
        }

        /// <summary><c>Application_Error</c> showed an error page itself (ADR 0231).</summary>
        private bool _errorPage;

        /// <summary>The statements of an error page shown by hand, and the route data it ran.</summary>
        private sealed record ErrorPageShape(StatementSyntax Execute, string RouteData, List<SyntaxNode> Dropped);

        /// <summary>
        /// <c>IController c = new HomeController(); c.Execute(new RequestContext(..., routeData));</c> with
        /// <c>Server.ClearError();</c>: the handler showed an error page and ended the error. <c>Server.ClearError()</c>,
        /// <c>Response.TrySkipIisCustomErrors = ...</c> and the controller go; the call runs the action again. Null for any other shape.
        /// </summary>
        private ErrorPageShape? ErrorPage(BlockSyntax body)
        {
            var statements = body.DescendantNodes().OfType<ExpressionStatementSyntax>().ToList();
            var clear = statements.Where(s => s.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ClearError", Expression: IdentifierNameSyntax { Identifier.ValueText: "Server" } }, ArgumentList.Arguments.Count: 0 }).ToList();
            var execute = statements.Where(s => s.Expression is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Execute", Expression: IdentifierNameSyntax },
                ArgumentList.Arguments: [{ Expression: ObjectCreationExpressionSyntax { ArgumentList.Arguments: [_, { Expression: IdentifierNameSyntax }] } context }],
            } && SimpleName(((ObjectCreationExpressionSyntax)((InvocationExpressionSyntax)s.Expression).ArgumentList.Arguments[0].Expression).Type) == "RequestContext").ToList();
            if (clear.Count == 0 || execute is not [var call] || global.Members.Any(m => MemberNames(m).Contains("ReExecute")))
            {
                return null;
            }

            var invocation = (InvocationExpressionSyntax)call.Expression;
            var controller = ((IdentifierNameSyntax)((MemberAccessExpressionSyntax)invocation.Expression).Expression).Identifier.ValueText;
            var routeData = ((ObjectCreationExpressionSyntax)invocation.ArgumentList.Arguments[0].Expression).ArgumentList!.Arguments[1].Expression.ToString();
            var declarations = body.DescendantNodes().OfType<LocalDeclarationStatementSyntax>()
                .Where(d => d.Declaration.Variables.Any(v => v.Identifier.ValueText == controller)).ToList();
            if (declarations is not [{ Declaration.Variables: [{ Initializer.Value: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } creation }] } declaration]
                || SimpleName(creation.Type)?.EndsWith("Controller", StringComparison.Ordinal) != true
                || body.DescendantNodes().OfType<IdentifierNameSyntax>().Count(i => i.Identifier.ValueText == controller) != 1)
            {
                return null;
            }

            var skip = statements.Where(s => s.Expression is AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TrySkipIisCustomErrors", Expression: IdentifierNameSyntax { Identifier.ValueText: "Response" } } });
            return new ErrorPageShape(call, routeData, [.. clear, .. skip, declaration]);
        }

        /// <summary><c>Application_Error</c> as <c>public static async Task Application_Error(HttpContext context, RequestDelegate next)</c>.</summary>
        private string ErrorMiddleware(MethodDeclarationSyntax handler, List<StatementSyntax> body, string exception)
        {
            var content = globalSource.Content;
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lineStart = content.LastIndexOf('\n', Math.Max(handler.SpanStart - 1, 0)) + 1;
            var indent = content[lineStart..handler.SpanStart];
            var leading = handler.GetLeadingTrivia().ToFullString();
            var inner = indent + "    ";
            var text = new StringBuilder(leading[..(leading.Length - indent.Length)]);
            text.Append(indent).Append($"// Was Application_Error: sees every unhandled exception, then lets it go on to the server (ADR 0116).{newline}");
            text.Append(indent).Append($"public static async Task {handler.Identifier.ValueText}(HttpContext context, RequestDelegate next){newline}");
            text.Append(indent).Append('{').Append(newline);
            text.Append(inner).Append($"try{newline}");
            text.Append(inner).Append('{').Append(newline);
            text.Append(inner).Append($"    await next(context);{newline}");
            text.Append(inner).Append('}').Append(newline);
            text.Append(inner).Append($"catch (Exception {exception}){newline}");
            text.Append(inner).Append('{').Append(newline);
            if (body.Count > 0)
            {
                text.Append(Reindented(body, inner + "    ", newline)).Append(newline);
            }

            text.Append(inner).Append($"    throw;{newline}");
            text.Append(inner).Append('}').Append(newline);
            text.Append(indent).Append('}').Append(newline);
            return text.ToString();
        }

        private static bool IsStatic(MemberDeclarationSyntax member) =>
            member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax
            || member.Modifiers.Any(SyntaxKind.StaticKeyword) || member.Modifiers.Any(SyntaxKind.ConstKeyword);

        /// <summary>
        /// Checks a handler body can run as static middleware: no <c>this</c>, no <c>HttpApplication</c> member, no instance
        /// member, no <c>HttpContext.Current</c>, no <c>return</c>, and neither <c>sender</c> nor <c>e</c> read.
        /// </summary>
        private void Handler(MethodDeclarationSyntax handler, List<string> problems, out List<StatementSyntax> body, bool sessionTargets = false, IReadOnlyList<TextSpan>? skipped = null)
        {
            var name = handler.Identifier.ValueText;
            body = handler.Body?.Statements.ToList() ?? [];
            if (handler.Body is null || handler.Modifiers.Any(SyntaxKind.StaticKeyword) || handler.ReturnType.ToString() != "void"
                || handler.ParameterList.Parameters.Count is not (0 or 2))
            {
                problems.Add($"{name} is not an instance void handler with a body");
                return;
            }

            if (handler.Body.DescendantNodes().OfType<VariableDeclaratorSyntax>().FirstOrDefault(v => v.Identifier.ValueText is "context" or "next" or "action") is { } clash
                && !(skipped is not null && clash.Identifier.ValueText == "action"))
            {
                problems.Add($"{name}: line {Line(clash)} declares {clash.Identifier.ValueText}, which the middleware uses");
                return;
            }

            var parameters = handler.ParameterList.Parameters.Select(p => p.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            var instance = global.Members.Where(m => !IsStatic(m) && !_madeStatic.Contains(m)).SelectMany(MemberNames).ToHashSet(StringComparer.Ordinal);
            foreach (var node in handler.Body.DescendantNodes())
            {
                if (skipped is not null && skipped.Any(span => span.Contains(node.Span)))
                {
                    continue;
                }

                var line = $"{name}: line {Line(node)}";
                switch (node)
                {
                    case ThisExpressionSyntax or BaseExpressionSyntax:
                        problems.Add($"{line} uses this");
                        return;
                    case ReturnStatementSyntax:
                        problems.Add($"{line} returns early");
                        return;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } when SimpleName(on) == "HttpContext"
                        && !(sessionTargets && IsSessionTarget(node.Parent)):
                        problems.Add($"{line} reads HttpContext.Current");
                        return;
                    case IdentifierNameSyntax id when !IsMemberName(id):
                        var text = id.Identifier.ValueText;
                        if (parameters.Contains(text))
                        {
                            problems.Add($"{line} reads {text}");
                            return;
                        }

                        // Session_Start ran after authentication, so its User was the request's principal: context.User.
                        // Application_BeginRequest ran before it, when User was still null; that one is not carried.
                        if (ApplicationMembers.Contains(text) && !(sessionTargets && text == "Session" && IsSessionTarget(id))
                            && !(sessionTargets && text == "User"))
                        {
                            problems.Add($"{line} uses {text}, an HttpApplication member");
                            return;
                        }

                        if (instance.Contains(text))
                        {
                            problems.Add($"{line} uses {text}, an instance member");
                            return;
                        }

                        break;
                }
            }
        }

        /// <summary><c>Session[k]</c> or <c>HttpContext.Current.Session[k]</c> as the target of a plain assignment.</summary>
        private static bool IsSessionTarget(SyntaxNode? node)
        {
            var element = node?.FirstAncestorOrSelf<ElementAccessExpressionSyntax>();
            return element?.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment
                   && assignment.Left == element && SessionKey(element) is not null;
        }

        /// <summary>The key of <c>Session[k]</c> or <c>HttpContext.Current.Session[k]</c>, or null.</summary>
        private static ExpressionSyntax? SessionKey(ElementAccessExpressionSyntax element) =>
            element is { ArgumentList.Arguments: [{ NameColon: null } key] }
            && (element.Expression is IdentifierNameSyntax { Identifier.ValueText: "Session" }
                || element.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Session", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } }
                && SimpleName(on) == "HttpContext")
                ? key.Expression
                : null;

        /// <summary>
        /// <c>Session_Start</c>'s statements as <c>ISession</c> writes: each must be <c>Session[k] = v;</c>, which becomes
        /// <c>SetString(k, ...)</c> with <c>v</c> as text, the way a view printed it (<c>ISession</c> holds no objects).
        /// </summary>
        private List<StatementSyntax> SessionStores(MethodDeclarationSyntax handler, List<string> problems)
        {
            Handler(handler, problems, out var body, sessionTargets: true);
            var stores = new List<StatementSyntax>();
            foreach (var statement in body)
            {
                if (statement is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: ElementAccessExpressionSyntax target, Right: var value } }
                    || SessionKey(target) is not { } key)
                {
                    problems.Add($"Session_Start: line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}` is not a Session[key] = value store");
                    continue;
                }

                key = WithContextUser(key);
                value = WithContextUser(value);
                var text = value is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or InterpolatedStringExpressionSyntax
                    ? value.ToString()
                    : $"Convert.ToString({value}, CultureInfo.CurrentCulture)";
                stores.Add(SyntaxFactory.ParseStatement($"context.Session.SetString({key}, {text});").WithTriviaFrom(statement));
            }

            return stores;
        }

        /// <summary><paramref name="expression"/> with each bare <c>User</c> (<c>HttpApplication.User</c>) read as <c>context.User</c> (ADR 0090).</summary>
        private static ExpressionSyntax WithContextUser(ExpressionSyntax expression) =>
            expression.ReplaceNodes(
                expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == "User" && !IsMemberName(i)),
                (original, _) => SyntaxFactory.ParseExpression("context.User").WithTriviaFrom(original));

        /// <summary>A handler as <c>public static Task Name(HttpContext context, RequestDelegate next)</c>, with its comments.</summary>
        private string Middleware(MethodDeclarationSyntax handler, List<StatementSyntax> body, bool sessionStart)
        {
            var content = globalSource.Content;
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lineStart = content.LastIndexOf('\n', Math.Max(handler.SpanStart - 1, 0)) + 1;
            var indent = content[lineStart..handler.SpanStart];
            var leading = handler.GetLeadingTrivia().ToFullString();
            var name = handler.Identifier.ValueText;
            var text = new StringBuilder(leading[..(leading.Length - indent.Length)]);
            text.Append(indent).Append(sessionStart
                ? $"// Was Session_Start: runs for MVC controller requests whose session is new (ADR 0080).{newline}"
                : $"// Was Application_BeginRequest: runs first, for every request, static files included (ADR 0080).{newline}");
            text.Append(indent).Append(sessionStart ? "public static async Task " : "public static Task ")
                .Append(name).Append($"(HttpContext context, RequestDelegate next){newline}");
            text.Append(indent).Append('{').Append(newline);
            var inner = indent + "    ";
            if (sessionStart)
            {
                text.Append(inner).Append($"if (context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is {{ }} action{newline}");
                text.Append(inner).Append($"    && typeof(Controller).IsAssignableFrom(action.ControllerTypeInfo)){newline}");
                text.Append(inner).Append('{').Append(newline);
                text.Append(inner).Append($"    await context.Session.LoadAsync();{newline}");
                text.Append(inner).Append($"    if (!context.Session.Keys.Any()){newline}");
                text.Append(inner).Append($"    {{{newline}");
                text.Append(Reindented(body, inner + "        ", newline));
                text.Append(inner).Append($"    }}{newline}");
                text.Append(inner).Append('}').Append(newline).Append(newline);
                text.Append(inner).Append($"await next(context);{newline}");
            }
            else
            {
                if (body.Count > 0)
                {
                    text.Append(Reindented(body, inner, newline)).Append(newline);
                }

                text.Append(inner).Append($"return next(context);{newline}");
            }

            text.Append(indent).Append('}').Append(newline);
            return text.ToString();
        }

        /// <summary>Statements with their comments, moved to <paramref name="indent"/>, each line ended.</summary>
        private static string Reindented(List<StatementSyntax> statements, string indent, string newline)
        {
            var lines = string.Concat(statements.Select(s => s.ToFullString())).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
            {
                lines.RemoveAt(0);
            }

            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }

            var common = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            return string.Concat(lines.Select(l => (string.IsNullOrWhiteSpace(l) ? "" : indent + l[common..].TrimEnd()) + newline));
        }

        /// <summary>
        /// Rewrites <c>Global.asax.cs</c> as a static class: <paramref name="edits"/> (removed statements and members) plus the
        /// class header, <c>Application_Start</c> gone, and each handler as middleware; and deletes <c>Global.asax</c>.
        /// </summary>
        private string StaticClass(RequestEvents events, MethodDeclarationSyntax? start, List<(TextSpan Span, string Text)> edits)
        {
            var content = globalSource.Content;
            if (start is not null)
            {
                // Application_Start goes whole, with the statements already taken out of it; or what it still does stays,
                // static, for Program.cs to call (ADR 0231).
                var whole = MemberSpan(content, start);
                edits.RemoveAll(e => whole.Contains(e.Span));
                edits.Add((whole, events.Start?.Text ?? ""));
            }

            foreach (var helper in events.Start?.MadeStatic ?? [])
            {
                edits.Add(MakeStatic(helper));
            }

            if (events.HasSession)
            {
                // After the last handler, so the members keep their order.
                var last = events.Handlers.Keys.Max(h => h.FullSpan.End);
                var newlineText = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var anyHandler = events.Handlers.Keys.First();
                var handlerLine = content.LastIndexOf('\n', Math.Max(anyHandler.SpanStart - 1, 0)) + 1;
                edits.Add((new TextSpan(last, 0), HasSessionText(content[handlerLine..anyHandler.SpanStart], newlineText)));
            }

            foreach (var (handler, text) in events.Handlers)
            {
                edits.Add((handler.FullSpan, text));
            }

            // "public class MvcApplication : HttpApplication" → "public static class MvcApplication".
            var modifiers = global.Modifiers.Count > 0 ? global.Modifiers.Span : global.Keyword.Span;
            var header = string.Join(" ", global.Modifiers.Select(m => m.Text).Where(m => m is not "sealed").Append("static").Append("class"))
                         + " " + global.Identifier.ValueText;
            edits.Add((TextSpan.FromBounds(modifiers.Start, global.BaseList!.Span.End), header));

            var builder = new StringBuilder(content);
            foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start))
            {
                builder.Remove(span.Start, span.Length).Insert(span.Start, text);
            }

            var namespaces = events.Handlers.Count > 0 ? new List<string> { "System.Threading.Tasks", "Microsoft.AspNetCore.Http" } : [];
            if (events.SessionStart is not null)
            {
                namespaces.AddRange(["System", "System.Globalization", "System.Linq", "Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Controllers"]);
            }

            if (events.HasSession)
            {
                namespaces.AddRange(["Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Controllers"]);
            }

            if (events.Handlers.Values.Any(h => h.Contains(".Split(',').Select(", StringComparison.Ordinal)))
            {
                namespaces.AddRange(["System", "System.Linq"]);
            }

            if (events.ErrorPage)
            {
                namespaces.Add("Microsoft.AspNetCore.Routing");
            }

            if (events.Error is not null)
            {
                namespaces.Add("System");
                if (events.Handlers[events.Error].Contains("context.Request.GetEncoded", StringComparison.Ordinal))
                {
                    namespaces.Add("Microsoft.AspNetCore.Http.Extensions");
                }
            }

            var result = WithoutDeadUsings(builder.ToString());
            var root = CSharpSyntaxTree.ParseText(result).GetRoot();
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            if (ConstructorInjection.AddUsings(root, result, newline, [.. namespaces]) is var (addSpan, addText))
            {
                result = result[..addSpan.Start] + addText + result[addSpan.End..];
            }

            var markup = globalSource.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? globalSource.Path[..^3] : null;
            if (markup is not null && project.Files.ContainsKey(markup))
            {
                _files[markup] = null;
            }

            return result;
        }

        /// <summary>Program.cs lines that set up session, before <c>builder.Build()</c>.</summary>
        private static string SessionServices(SessionSetup session)
        {
            var text = new StringBuilder();
            text.AppendLine("// Was <sessionState> in Web.config: in-process session, under the legacy cookie name (ADR 0080).");
            text.AppendLine("builder.Services.AddDistributedMemoryCache();");
            if (session.TimeoutMinutes is { } minutes)
            {
                text.AppendLine("builder.Services.AddSession(options =>");
                text.AppendLine("{");
                text.AppendLine($"    options.Cookie.Name = {Quote(session.CookieName)};");
                text.AppendLine($"    options.IdleTimeout = TimeSpan.FromMinutes({minutes});");
                text.AppendLine("});");
            }
            else
            {
                text.AppendLine($"builder.Services.AddSession(options => options.Cookie.Name = {Quote(session.CookieName)});");
            }

            return text.ToString();
        }
    }
}
