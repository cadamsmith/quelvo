using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework, rewrites an <c>IHttpModule</c> in place as middleware of the
/// same name: its event handlers run from <c>InvokeAsync</c> in System.Web's event order (ADR 0100).
/// </summary>
/// <remarks>
/// <para>Applies to a class whose base list names <c>IHttpModule</c>, whose <c>Init</c> only subscribes methods of the
/// class (<c>app.Event += Method;</c>) to mapped events, whose <c>Dispose</c> is empty, and whose handlers take
/// <c>(object sender, EventArgs e)</c> and use <c>sender</c> only in <c>var x = ((HttpApplication)sender).Context;</c>.
/// Anything else leaves the module with a note.</para>
/// <list type="bullet">
/// <item>BeginRequest, AuthenticateRequest, PostAuthenticateRequest, AuthorizeRequest, PostAuthorizeRequest run before
/// <c>next</c>, in that order; EndRequest and PreSendRequestHeaders run in <c>Response.OnStarting</c>, so a request
/// ended early still gets them; Error runs in a <c>catch</c> around all of it, which rethrows.</item>
/// <item>A handler's parameters become <c>(HttpContext x)</c> (and <c>Exception exception</c> for Error, which replaces
/// <c>Server.GetLastError()</c>).</item>
/// <item><c>x.ApplicationInstance.CompleteRequest()</c> becomes <c>CompleteRequest(x)</c>, which marks the request done:
/// as in System.Web, the handler goes on, and the pipeline then skips the later events and <c>next</c>.</item>
/// </list>
/// <para>Runs before <c>aspnetcore-request-members</c>, which then sees the handlers' contexts as ASP.NET Core's. What
/// has no match (<c>FormsAuthentication</c>, <c>SuppressFormsAuthenticationRedirect</c>, ...) fails to compile.</para>
/// </remarks>
public sealed partial class HttpModuleMiddlewareCodemod : IProjectCodemod
{
    private const string Completed = "Completed";
    private const string CompleteRequest = "CompleteRequest";

    private static readonly string[] Before = ["BeginRequest", "AuthenticateRequest", "PostAuthenticateRequest", "AuthorizeRequest", "PostAuthorizeRequest"];
    private static readonly string[] Starting = ["EndRequest", "PreSendRequestHeaders"];
    private const string Error = "Error";

    public string Name => "ihttpmodule-to-middleware";

    public bool CanApply(ProjectSnapshot project) =>
        LibrarySdk().IsMatch(project.ProjectText)
        && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("IHttpModule", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Value.Contains("IHttpModule", StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var modules = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(IsModule).ToList();
            if (modules.Count == 0)
            {
                continue;
            }

            var newline = ConstructorInjection.NewlineOf(content);
            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var module in modules)
            {
                var (moduleEdits, reason) = Plan(module, root.SyntaxTree.GetText(), newline);
                if (moduleEdits is null)
                {
                    notes.Add($"{path}: {module.Identifier.ValueText} is left as an IHttpModule: {reason}. Rewrite it as middleware by hand (ADR 0100).");
                    continue;
                }

                edits.AddRange(moduleEdits);
                var name = QualifiedName(module);
                notes.Add($"{path}: {module.Identifier.ValueText} is now middleware (ADR 0100). Each app replaces its Web.config <modules> entry with "
                          + $"app.UseMiddleware<{name}>(); after app.UseAuthentication() and before app.UseAuthorization(), inside any "
                          + "UseExceptionHandler. EndRequest now runs as the response starts, not after it is sent; move anything that needs "
                          + "the finished response to Response.OnCompleted. FormsAuthentication calls need the app's cookie authentication "
                          + "(HttpContext.SignInAsync).");
            }

            if (edits.Count == 0)
            {
                continue;
            }

            if (ConstructorInjection.AddUsings(root, content, newline, "System", "System.Threading.Tasks", "Microsoft.AspNetCore.Http") is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private static bool IsModule(ClassDeclarationSyntax type) =>
        type.BaseList?.Types.Any(b => b.Type.ToString() is "IHttpModule" or "System.Web.IHttpModule") == true;

    private sealed record Handler(MethodDeclarationSyntax Method, string Context, LocalDeclarationStatementSyntax? ContextLocal);

    /// <summary>The edits that turn <paramref name="module"/> into middleware, or why it cannot be done.</summary>
    private static (List<(TextSpan, string)>? Edits, string Reason) Plan(ClassDeclarationSyntax module, SourceText text, string newline)
    {
        var methods = module.Members.OfType<MethodDeclarationSyntax>().ToList();
        var init = methods.SingleOrDefault(m => m.Identifier.ValueText == "Init" && m.ParameterList.Parameters.Count == 1);
        var dispose = methods.SingleOrDefault(m => m.Identifier.ValueText == "Dispose" && m.ParameterList.Parameters.Count == 0);
        if (init?.Body is null || dispose is null)
        {
            return (null, "Init or Dispose is not a plain method");
        }

        if (dispose.Body is not { Statements.Count: 0 })
        {
            return (null, "Dispose does work, which middleware has no place for");
        }

        // A static constructor stays: it runs once, as before, and doesn't clash with the generated one (ADR 0172).
        if (module.Members.OfType<ConstructorDeclarationSyntax>().Any(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword))
            || module.Members.Any(m => MemberName(m) is "InvokeAsync" or "next" or Completed or CompleteRequest))
        {
            return (null, "it has an instance constructor or a member named InvokeAsync, next, Completed or CompleteRequest");
        }

        var app = init.ParameterList.Parameters[0].Identifier.ValueText;
        var subscriptions = new List<(string Event, string Method)>();
        foreach (var statement in init.Body.Statements)
        {
            if (statement is not ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        RawKind: (int)SyntaxKind.AddAssignmentExpression,
                        Left: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target } member,
                        Right: IdentifierNameSyntax handler,
                    },
                } || target.Identifier.ValueText != app)
            {
                return (null, $"Init does more than subscribe methods of the class to events ({statement.ToString().Trim()})");
            }

            var name = member.Name.Identifier.ValueText;
            if (!Before.Contains(name) && !Starting.Contains(name) && name != Error)
            {
                return (null, $"it handles {name}, which has no place in the middleware");
            }

            subscriptions.Add((name, handler.Identifier.ValueText));
        }

        var handlers = new Dictionary<string, Handler>(StringComparer.Ordinal);
        foreach (var methodName in subscriptions.Select(s => s.Method).Distinct())
        {
            var candidates = methods.Where(m => m.Identifier.ValueText == methodName).ToList();
            if (candidates is not [{ Body: not null, ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } method]
                || method.ParameterList.Parameters.Count != 2
                || method.Modifiers.Any(m => m.IsKind(SyntaxKind.AsyncKeyword)))
            {
                return (null, $"{methodName} is not one void (object, EventArgs) method of the class");
            }

            if (module.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => i.Identifier.ValueText == methodName && !init.Span.Contains(i.Span)))
            {
                return (null, $"{methodName} is used outside Init");
            }

            var sender = method.ParameterList.Parameters[0].Identifier.ValueText;
            var args = method.ParameterList.Parameters[1].Identifier.ValueText;
            var local = method.Body!.Statements.OfType<LocalDeclarationStatementSyntax>().SingleOrDefault(s => IsContextOf(s, sender));
            var context = local?.Declaration.Variables[0].Identifier.ValueText ?? "context";
            var others = method.Body.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(i => local is null || !local.Span.Contains(i.Span)).ToList();
            if (others.Any(i => i.Identifier.ValueText == sender || i.Identifier.ValueText == args))
            {
                return (null, $"{methodName} uses its sender or event arguments other than through ((HttpApplication)sender).Context");
            }

            if (local is null && others.Any(i => i.Identifier.ValueText == context)
                || others.Any(i => i.Identifier.ValueText == "exception")
                || method.Body.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText == "exception"))
            {
                return (null, $"{methodName} already uses the name context or exception");
            }

            if (method.Body.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Any(m => m.Name.Identifier.ValueText == "ClearError"))
            {
                return (null, $"{methodName} calls Server.ClearError(), which has no match");
            }

            handlers[methodName] = new Handler(method, context, local);
        }

        var errorHandlers = subscriptions.Where(s => s.Event == Error).Select(s => s.Method).ToHashSet(StringComparer.Ordinal);
        if (handlers.Values.Any(h => !errorHandlers.Contains(h.Method.Identifier.ValueText) && GetLastErrors(h.Method).Any()))
        {
            return (null, "Server.GetLastError() is read outside an Error handler");
        }

        var edits = new List<(TextSpan, string)>();
        foreach (var handler in handlers.Values)
        {
            var isError = errorHandlers.Contains(handler.Method.Identifier.ValueText);
            edits.Add((handler.Method.ParameterList.Span, isError ? $"(HttpContext {handler.Context}, Exception exception)" : $"(HttpContext {handler.Context})"));
            if (handler.ContextLocal is { } local)
            {
                var line = text.Lines.GetLineFromPosition(local.SpanStart);
                edits.Add((TextSpan.FromBounds(line.Start, text.Lines.GetLineFromPosition(local.Span.End).EndIncludingLineBreak), ""));
            }

            foreach (var read in GetLastErrors(handler.Method))
            {
                edits.Add((read.Span, "exception"));
            }

            foreach (var complete in handler.Method.Body!.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsCompleteRequest))
            {
                var on = ((MemberAccessExpressionSyntax)((MemberAccessExpressionSyntax)complete.Expression).Expression).Expression;
                edits.Add((complete.Span, $"{CompleteRequest}({on})"));
            }
        }

        // The base list: IHttpModule goes; the colon with it when it was the only base.
        var bases = module.BaseList!;
        var moduleBase = bases.Types.First(b => b.Type.ToString() is "IHttpModule" or "System.Web.IHttpModule");
        if (bases.Types.Count == 1)
        {
            var start = bases.GetLeadingTrivia().Any() ? bases.FullSpan.Start : module.Identifier.Span.End;
            edits.Add((TextSpan.FromBounds(start, bases.Span.End), ""));
        }
        else
        {
            var index = bases.Types.IndexOf(moduleBase);
            var span = index == 0
                ? TextSpan.FromBounds(moduleBase.SpanStart, bases.Types[1].SpanStart)
                : TextSpan.FromBounds(bases.Types.GetSeparator(index - 1).SpanStart, moduleBase.Span.End);
            edits.Add((span, ""));
        }

        // Init becomes the middleware; Dispose goes, with the blank line after it.
        var indent = text.Lines.GetLineFromPosition(init.SpanStart).ToString()[..(init.SpanStart - text.Lines.GetLineFromPosition(init.SpanStart).Start)];
        // From Init's own comments (not the directives before them: ADR 0163) to the end of its last line.
        var initStart = text.Lines.GetLineFromPosition(MemberTrivia.CommentStart(init)).Start;
        edits.Add((TextSpan.FromBounds(initStart, text.Lines.GetLineFromPosition(init.Span.End).End), Middleware(module, subscriptions, errorHandlers, indent, newline)));
        edits.Add((LinesOf(dispose, text), ""));
        return (edits, "");
    }

    private static string Middleware(ClassDeclarationSyntax module, List<(string Event, string Method)> subscriptions, HashSet<string> errorHandlers,
        string indent, string newline)
    {
        var step = "    ";
        var b = new StringBuilder();
        void Line(int depth = 0, string line = "") => b.Append(line.Length == 0 ? newline : indent + string.Concat(Enumerable.Repeat(step, depth)) + line + newline);

        Line(0, "private static readonly object " + Completed + " = new object();");
        Line();
        Line(0, "private readonly RequestDelegate next;");
        Line();
        Line(0, $"public {module.Identifier.ValueText}(RequestDelegate next)");
        Line(0, "{");
        Line(1, "this.next = next;");
        Line(0, "}");
        Line();
        Line(0, "public async Task InvokeAsync(HttpContext context)");
        Line(0, "{");
        var starting = Starting.SelectMany(e => subscriptions.Where(s => s.Event == e)).ToList();
        if (starting.Count > 0)
        {
            Line(1, "context.Response.OnStarting(() =>");
            Line(1, "{");
            foreach (var s in starting)
            {
                Line(2, $"{s.Method}(context);");
            }

            Line(2, "return Task.CompletedTask;");
            Line(1, "});");
            Line();
        }

        var depth = errorHandlers.Count > 0 ? 2 : 1;
        if (errorHandlers.Count > 0)
        {
            Line(1, "try");
            Line(1, "{");
        }

        foreach (var s in Before.SelectMany(e => subscriptions.Where(s => s.Event == e)))
        {
            Line(depth, $"{s.Method}(context);");
            Line(depth, $"if (context.Items.ContainsKey({Completed}))");
            Line(depth, "{");
            Line(depth + 1, "return;");
            Line(depth, "}");
            Line();
        }

        Line(depth, "await next(context);");
        if (errorHandlers.Count > 0)
        {
            Line(1, "}");
            Line(1, "catch (Exception exception)");
            Line(1, "{");
            foreach (var s in subscriptions.Where(s => s.Event == Error))
            {
                Line(2, $"{s.Method}(context, exception);");
            }

            Line(2, "throw;");
            Line(1, "}");
        }

        Line(0, "}");
        Line();
        Line(0, "/// <summary>Was HttpApplication.CompleteRequest(): the rest of this request's events, and the app, are skipped.</summary>");
        Line(0, $"private static void {CompleteRequest}(HttpContext context)");
        Line(0, "{");
        Line(1, $"context.Items[{Completed}] = true;");
        b.Append(indent).Append('}');
        return b.ToString();
    }

    /// <summary><c>var x = ((HttpApplication)sender).Context;</c></summary>
    private static bool IsContextOf(LocalDeclarationStatementSyntax statement, string sender) =>
        statement.Declaration.Variables is [{ Initializer.Value: MemberAccessExpressionSyntax
        {
            Name.Identifier.ValueText: "Context",
            Expression: ParenthesizedExpressionSyntax { Expression: CastExpressionSyntax { Type: var type, Expression: IdentifierNameSyntax cast } },
        } }]
        && type.ToString() is "HttpApplication" or "System.Web.HttpApplication"
        && cast.Identifier.ValueText == sender;

    private static IEnumerable<InvocationExpressionSyntax> GetLastErrors(MethodDeclarationSyntax method) =>
        method.Body!.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.ArgumentList.Arguments.Count == 0
            && i.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetLastError", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server" } });

    private static bool IsCompleteRequest(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments.Count == 0
        && invocation.Expression is MemberAccessExpressionSyntax
        {
            Name.Identifier.ValueText: "CompleteRequest", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ApplicationInstance" },
        };

    /// <summary>
    /// The member's lines (its comments included; the blank line before it and any <c>#region</c> or other directive
    /// before its comments not, ADR 0163), and one blank line after it if there is one.
    /// </summary>
    private static TextSpan LinesOf(MemberDeclarationSyntax member, SourceText text)
    {
        var first = text.Lines.GetLineFromPosition(MemberTrivia.CommentStart(member));
        var last = text.Lines.GetLineFromPosition(member.Span.End);
        var end = last.EndIncludingLineBreak;
        if (last.LineNumber + 1 < text.Lines.Count && string.IsNullOrWhiteSpace(text.Lines[last.LineNumber + 1].ToString()))
        {
            end = text.Lines[last.LineNumber + 1].EndIncludingLineBreak;
        }

        return TextSpan.FromBounds(first.Start, end);
    }

    private static string? MemberName(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax m => m.Identifier.ValueText,
        PropertyDeclarationSyntax p => p.Identifier.ValueText,
        FieldDeclarationSyntax f => f.Declaration.Variables.FirstOrDefault()?.Identifier.ValueText,
        _ => null,
    };

    private static string QualifiedName(ClassDeclarationSyntax type) =>
        type.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>() is { } ns ? $"{ns.Name}.{type.Identifier.ValueText}" : type.Identifier.ValueText;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();
}
