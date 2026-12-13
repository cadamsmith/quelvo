using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

public sealed partial class GlobalAsaxProgramCodemod
{
    private sealed partial class Translation
    {
        /// <summary>Instance helpers <c>Application_Start</c>'s lift made static (ADR 0231): the handlers may call them too.</summary>
        private HashSet<MethodDeclarationSyntax> _madeStatic = [];

        /// <summary>
        /// <c>Application_AcquireRequestState</c>'s or <c>Application_EndRequest</c>'s body for a static method of the request
        /// (ADR 0231): <c>HttpContext.Current</c> and <c>Context</c> are <c>context</c>; <c>Request</c>, <c>Response</c>,
        /// <c>Session</c> and <c>User</c> are the context's; a test of the session against <c>null</c> is
        /// <c>HasSession(context)</c>, since ASP.NET Core's session is there for every request once <c>UseSession</c> ran;
        /// <c>UserLanguages</c> is the header split as System.Web split it. <c>return</c> stays: the body is a method of its
        /// own. <c>this</c>, <c>sender</c>, <c>e</c>, another <c>HttpApplication</c> member, an instance member, and in
        /// <c>Application_EndRequest</c> the response (it may have started) stop it.
        /// </summary>
        private BlockSyntax? StateBody(MethodDeclarationSyntax handler, bool session, List<string> problems, out bool usesSession)
        {
            usesSession = false;
            var name = handler.Identifier.ValueText;
            var endRequest = name == "Application_EndRequest";
            if (handler.Body is null || handler.Modifiers.Any(SyntaxKind.StaticKeyword) || handler.ReturnType.ToString() != "void"
                || handler.ParameterList.Parameters.Count is not (0 or 2))
            {
                problems.Add($"{name} is not an instance void handler with a body");
                return null;
            }

            var inner = Inner(name);
            if (global.Members.Any(m => MemberNames(m).Contains(inner)))
            {
                problems.Add($"{name}: the class has a member named {inner}, which the middleware would add");
                return null;
            }

            if (handler.Body.DescendantNodes().OfType<VariableDeclaratorSyntax>().FirstOrDefault(v => v.Identifier.ValueText is "context" or "next" or "action") is { } clash)
            {
                problems.Add($"{name}: line {Line(clash)} declares {clash.Identifier.ValueText}, which the middleware uses");
                return null;
            }

            var parameters = handler.ParameterList.Parameters.Select(p => p.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            var declared = global.Members.SelectMany(MemberNames).ToHashSet(StringComparer.Ordinal);
            var instance = global.Members.Where(m => !IsStatic(m) && !_madeStatic.Contains(m)).SelectMany(MemberNames).ToHashSet(StringComparer.Ordinal);
            var replacements = new Dictionary<SyntaxNode, string>();
            foreach (var node in handler.Body.DescendantNodes())
            {
                if (replacements.Keys.Any(r => r.Span.Contains(node.Span)))
                {
                    continue;
                }

                var line = $"{name}: line {Line(node)}";
                if (endRequest && node is MemberAccessExpressionSyntax response && OfContext(response, "Response", declared))
                {
                    problems.Add($"{line} uses the response, which may have started after the request");
                    return null;
                }

                switch (node)
                {
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } test
                        when (IsNull(test.Right) && IsSession(test.Left, declared)) || (IsNull(test.Left) && IsSession(test.Right, declared)):
                        replacements[test] = test.IsKind(SyntaxKind.EqualsExpression) ? "!HasSession(context)" : "HasSession(context)";
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UserLanguages" } languages when IsRequest(languages.Expression, declared):
                        replacements[languages] = RequestMembersCodemod.UserLanguages("context.Request", languages);
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } when SimpleName(on) == "HttpContext":
                        replacements[node] = "context";
                        break;
                    case ThisExpressionSyntax or BaseExpressionSyntax:
                        problems.Add($"{line} uses this");
                        return null;
                    case IdentifierNameSyntax id when !IsMemberName(id):
                        var text = id.Identifier.ValueText;
                        if (parameters.Contains(text))
                        {
                            problems.Add($"{line} reads {text}");
                            return null;
                        }

                        if (ApplicationMembers.Contains(text) && !declared.Contains(text))
                        {
                            if (text is "Context")
                            {
                                replacements[id] = "context";
                            }
                            else if (text is "Request" or "Session" or "User" || text == "Response" && !endRequest)
                            {
                                replacements[id] = "context." + text;
                            }
                            else
                            {
                                problems.Add($"{line} uses {text}, an HttpApplication member"
                                             + (text == "Response" ? ": after the request the response may have started" : ""));
                                return null;
                            }

                            break;
                        }

                        if (instance.Contains(text))
                        {
                            problems.Add($"{line} uses {text}, an instance member");
                            return null;
                        }

                        break;
                }
            }

            var rewritten = handler.Body.ReplaceNodes(replacements.Keys, (original, _) =>
                SyntaxFactory.ParseExpression(replacements[original]).WithTriviaFrom(original));
            usesSession = rewritten.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Any(m => m is { Name.Identifier.ValueText: "Session", Expression: IdentifierNameSyntax { Identifier.ValueText: "context" } });
            if (usesSession && !session)
            {
                problems.Add($"{name}: the app's session is not set up in Program.cs");
                return null;
            }

            return rewritten;
        }

        private static string Inner(string handler) => "On" + handler["Application_".Length..];

        private static bool IsNull(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression);

        /// <summary><c>Session</c>, <c>Context.Session</c> or <c>HttpContext.Current.Session</c>.</summary>
        private static bool IsSession(ExpressionSyntax expression, HashSet<string> declared) => OfContext(expression, "Session", declared);

        /// <summary><c>Request</c>, <c>Context.Request</c> or <c>HttpContext.Current.Request</c>.</summary>
        private static bool IsRequest(ExpressionSyntax expression, HashSet<string> declared) => OfContext(expression, "Request", declared);

        private static bool OfContext(ExpressionSyntax expression, string member, HashSet<string> declared) => expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText == member && !declared.Contains(member),
            MemberAccessExpressionSyntax access when access.Name.Identifier.ValueText == member => access.Expression switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "Context" } => !declared.Contains("Context"),
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } => SimpleName(on) == "HttpContext",
                _ => false,
            },
            _ => false,
        };

        /// <summary>
        /// The handler as middleware and its body as a static method of the request: <c>Application_AcquireRequestState</c>
        /// loads the session first, <c>Application_EndRequest</c> runs after the rest, failed requests included (ADR 0231).
        /// </summary>
        private string StateMiddleware(MethodDeclarationSyntax handler, BlockSyntax body, bool loadSession)
        {
            var content = globalSource.Content;
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lineStart = content.LastIndexOf('\n', Math.Max(handler.SpanStart - 1, 0)) + 1;
            var indent = content[lineStart..handler.SpanStart];
            var leading = handler.GetLeadingTrivia().ToFullString();
            var name = handler.Identifier.ValueText;
            var inner = Inner(name);
            var step = indent + "    ";
            var text = new StringBuilder(leading[..(leading.Length - indent.Length)]);
            if (name == "Application_EndRequest")
            {
                text.Append(indent).Append($"// Was Application_EndRequest: runs after the rest of every request, failed ones too (ADR 0231).{newline}");
                text.Append(indent).Append($"public static async Task {name}(HttpContext context, RequestDelegate next){newline}");
                text.Append(indent).Append('{').Append(newline);
                text.Append(step).Append($"try{newline}");
                text.Append(step).Append('{').Append(newline);
                text.Append(step).Append($"    await next(context);{newline}");
                text.Append(step).Append('}').Append(newline);
                text.Append(step).Append($"finally{newline}");
                text.Append(step).Append('{').Append(newline);
                text.Append(step).Append($"    {inner}(context);{newline}");
                text.Append(step).Append('}').Append(newline);
            }
            else
            {
                text.Append(indent).Append($"// Was Application_AcquireRequestState: runs for every request, once its session is there (ADR 0231).{newline}");
                text.Append(indent).Append($"public static async Task {name}(HttpContext context, RequestDelegate next){newline}");
                text.Append(indent).Append('{').Append(newline);
                if (loadSession)
                {
                    text.Append(step).Append($"if (HasSession(context)){newline}");
                    text.Append(step).Append('{').Append(newline);
                    text.Append(step).Append($"    await context.Session.LoadAsync();{newline}");
                    text.Append(step).Append('}').Append(newline).Append(newline);
                }

                text.Append(step).Append($"{inner}(context);{newline}");
                text.Append(step).Append($"await next(context);{newline}");
            }

            text.Append(indent).Append('}').Append(newline).Append(newline);
            text.Append(indent).Append($"private static void {inner}(HttpContext context){newline}");
            text.Append(indent).Append('{').Append(newline);
            if (body.Statements.Count > 0)
            {
                text.Append(Reindented([.. body.Statements], step, newline));
            }

            text.Append(indent).Append('}').Append(newline);
            return text.ToString();
        }

        /// <summary>
        /// <c>Application_Error</c> that showed an error page itself, as middleware (ADR 0231): it sees each unhandled exception
        /// and, when the handler tests for <c>HttpException</c>, the 404 of a URL no endpoint took, which MVC 5 raised as
        /// <c>HttpException(404)</c>. Its body runs as before, and the error action runs again through the app's pipeline,
        /// as <c>UseExceptionHandler</c> does. The error ends there, as <c>Server.ClearError()</c> ended it.
        /// </summary>
        private string ErrorPageMiddleware(MethodDeclarationSyntax handler, List<StatementSyntax> body, string exception)
        {
            var content = globalSource.Content;
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lineStart = content.LastIndexOf('\n', Math.Max(handler.SpanStart - 1, 0)) + 1;
            var indent = content[lineStart..handler.SpanStart];
            var leading = handler.GetLeadingTrivia().ToFullString();
            var step = indent + "    ";
            var notFound = body.Any(b => b.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == "HttpException"));
            var text = new StringBuilder(leading[..(leading.Length - indent.Length)]);
            text.Append(indent).Append($"// Was Application_Error, which showed an error page itself: it sees every unhandled exception{(notFound ? ", and the 404 of a" : "")}{newline}");
            if (notFound)
            {
                text.Append(indent).Append($"// URL no endpoint took, which MVC 5 raised as HttpException(404); the error action runs through the app again (ADR 0231).{newline}");
            }
            else
            {
                text.Append(indent).Append($"// and runs the error action through the app again (ADR 0231).{newline}");
            }

            text.Append(indent).Append($"public static async Task {handler.Identifier.ValueText}(HttpContext context, RequestDelegate next){newline}");
            text.Append(indent).Append('{').Append(newline);
            text.Append(step).Append($"Exception {exception};{newline}");
            text.Append(step).Append($"try{newline}");
            text.Append(step).Append('{').Append(newline);
            text.Append(step).Append($"    await next(context);{newline}");
            if (notFound)
            {
                text.Append(step).Append($"    if (context.Response.StatusCode != StatusCodes.Status404NotFound || context.Response.HasStarted || context.GetEndpoint() is not null){newline}");
                text.Append(step).Append($"    {{{newline}");
                text.Append(step).Append($"        return;{newline}");
                text.Append(step).Append($"    }}{newline}{newline}");
                text.Append(step).Append($"    {exception} = new HttpException(404, $\"The controller for path '{{context.Request.Path}}' was not found or does not implement IController.\");{newline}");
            }
            else
            {
                text.Append(step).Append($"    return;{newline}");
            }

            text.Append(step).Append('}').Append(newline);
            text.Append(step).Append($"catch (Exception caught) when (!context.Response.HasStarted){newline}");
            text.Append(step).Append('{').Append(newline);
            text.Append(step).Append($"    {exception} = caught;{newline}");
            text.Append(step).Append('}').Append(newline).Append(newline);
            text.Append(Reindented(body, step, newline));
            text.Append(indent).Append('}').Append(newline).Append(newline);
            text.Append(indent).Append($"// Was IController.Execute(new RequestContext(..., routeData)): the action runs again through the app's pipeline (ADR 0231).{newline}");
            text.Append(indent).Append($"private static async Task ReExecute(HttpContext context, RequestDelegate next, RouteData routeData){newline}");
            text.Append(indent).Append('{').Append(newline);
            text.Append(step).Append($"context.SetEndpoint(null);{newline}");
            text.Append(step).Append($"context.Request.RouteValues.Clear();{newline}");
            text.Append(step).Append($"context.Request.Path = \"/\" + routeData.Values[\"controller\"] + \"/\" + routeData.Values[\"action\"];{newline}");
            text.Append(step).Append($"await next(context);{newline}");
            text.Append(indent).Append('}').Append(newline);
            return text.ToString();
        }

        /// <summary>The <c>HasSession</c> helper the state handlers call, as a member at <paramref name="indent"/>.</summary>
        private static string HasSessionText(string indent, string newline) =>
            $"{newline}{indent}// System.Web gave a session to the handlers that asked for one: here, MVC controllers' actions (ADR 0080, ADR 0231).{newline}"
            + $"{indent}private static bool HasSession(HttpContext context) =>{newline}"
            + $"{indent}    context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is {{ }} action{newline}"
            + $"{indent}    && typeof(Controller).IsAssignableFrom(action.ControllerTypeInfo);{newline}";
    }
}
