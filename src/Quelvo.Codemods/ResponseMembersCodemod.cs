using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// The response half of <c>aspnetcore-request-members</c> (ADR 0170): moves the System.Web response members that have an
/// ASP.NET Core equivalent, in the same files. It runs after <c>http-handler-endpoint</c>, so a converted handler's
/// <c>ProcessRequestAsync</c> is already <c>async</c> (ADR 0164).
/// </summary>
/// <remarks>
/// <para>A response is <c>context.Response</c> for an ASP.NET Core context (<see cref="AspNetCoreReceivers"/>), or a
/// parameter or local declared <c>HttpResponse</c> or set from one.</para>
/// <list type="bullet">
/// <item>Everywhere: <c>OutputStream</c> → <c>Body</c>. Where it is passed on (to a writer, or a delegate that writes),
/// a statement in a block gets the request's <c>AllowSynchronousIO</c> turned on before it, once per block and response,
/// with a note: Kestrel throws on synchronous writes, which IIS allowed (ADR 0234). Elsewhere a note says so (ADR 0170); <c>AppendHeader(n, v)</c> and <c>AddHeader(n, v)</c> →
/// <c>Headers.Append(n, v)</c>.</item>
/// <item>Only as a statement in an <c>async</c> function (the innermost method, local function or lambda), outside a
/// <c>lock</c>: <c>Write(s)</c> → <c>await WriteAsync(s)</c> when <c>s</c> is plainly a string, and <c>BinaryWrite(b)</c>
/// → <c>await Body.WriteAsync(b)</c>. Elsewhere they are left, with a note: ASP.NET Core refuses synchronous body
/// writes by default.</item>
/// <item>Since ADR 0227: <c>Clear()</c> stays (an extension there); <c>StatusDescription</c> → the response feature's
/// <c>ReasonPhrase</c>; <c>TrySkipIisCustomErrors = x;</c>, <c>BufferOutput = false;</c>, <c>Charset = "";</c> and
/// <c>AppendToLog(s);</c> go (IIS only, or the default), the last with a note. <c>Charset = ""</c> kept System.Web from
/// adding a charset to the content type; ASP.NET Core adds none to one the app sets.</item>
/// <item>Left: <c>Redirect</c> (same name and meaning), <c>End</c> and <c>Cache</c> (no direct equivalent).</item>
/// </list>
/// </remarks>
public sealed class ResponseMembersCodemod : IProjectCodemod
{
    private const string AspNetCoreHttp = "Microsoft.AspNetCore.Http";

    public string Name => "aspnetcore-response-members";

    public bool CanApply(ProjectSnapshot project) => RequestMembersCodemod.Applies(project);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        using var controllers = AspNetCoreReceivers.Controllers(project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value));
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in RequestMembersCodemod.Sources(project))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            var usesExtensions = false;
            var synchronous = new HashSet<(int Block, string Response)>();

            foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                if (!AspNetCoreReceivers.IsResponse(access.Expression))
                {
                    continue;
                }

                var on = access.Expression.ToString();
                var call = access.Parent is InvocationExpressionSyntax invocation && invocation.Expression == access ? invocation : null;
                switch (access.Name.Identifier.ValueText)
                {
                    case "OutputStream" when call is null:
                        edits.Add((access.Name.Span, "Body"));
                        if (access.Parent is ArgumentSyntax && access.FirstAncestorOrSelf<StatementSyntax>() is { Parent: BlockSyntax block } passing)
                        {
                            // Passed on to code that may write synchronously, as IIS allowed: this request allows it (ADR 0234).
                            if (synchronous.Add((block.SpanStart, on)))
                            {
                                var newline = ConstructorInjection.NewlineOf(content);
                                edits.Add((new TextSpan(content.LastIndexOf('\n', Math.Max(passing.SpanStart - 1, 0)) + 1, 0),
                                    $"{ConstructorInjection.Indent(content, passing)}{on}.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;{newline}"));
                                notes.Add($"{path}: line {Line(access)}: Response.OutputStream is now Body, passed on to code that may write to it "
                                          + "synchronously: the request allows synchronous I/O, as IIS did (ADR 0234). A thread waits while it writes; "
                                          + "the writer's async methods would free it.");
                            }
                        }
                        else if (access.Parent is ArgumentSyntax)
                        {
                            notes.Add($"{path}: line {Line(access)}: Response.OutputStream is now Body. A writer over it that writes "
                                      + "synchronously (XmlWriter, StreamWriter, ...) throws at run time unless AllowSynchronousIO is on; "
                                      + "write to a buffer and copy it with await Body.WriteAsync, or use the writer's async methods.");
                        }

                        break;
                    // An extension method in Microsoft.AspNetCore.Http: status, headers and body cleared (ADR 0227).
                    case "Clear" when call is { ArgumentList.Arguments.Count: 0 }:
                        usesExtensions = true;
                        break;
                    case "StatusDescription" when call is null:
                        edits.Add((access.Span, $"{on}.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>()!.ReasonPhrase"));
                        break;
                    // IIS's custom error pages and its log have no ASP.NET Core counterpart; output off buffering is the default,
                    // and so is a content type sent as set, with no charset added (Charset = "").
                    case "TrySkipIisCustomErrors" or "BufferOutput" or "Charset" when call is null
                        && access.Parent is AssignmentExpressionSyntax { Parent: ExpressionStatementSyntax statement } assignment && assignment.Left == access
                        && (access.Name.Identifier.ValueText == "TrySkipIisCustomErrors"
                            || access.Name.Identifier.ValueText == "BufferOutput" && assignment.Right.IsKind(SyntaxKind.FalseLiteralExpression)
                            || access.Name.Identifier.ValueText == "Charset" && assignment.Right is LiteralExpressionSyntax { Token.ValueText: "" }):
                        edits.Add((WholeLine(content, statement), ""));
                        break;
                    case "AppendToLog" when call is { Parent: ExpressionStatementSyntax logged }:
                        edits.Add((WholeLine(content, logged), ""));
                        notes.Add($"{path}: line {Line(call)}: Response.AppendToLog is dropped: it added to the IIS log line, which ASP.NET Core does not "
                                  + "write. Log through ILogger if the text is still wanted (ADR 0227).");
                        break;
                    case "AppendHeader" or "AddHeader" when call is { ArgumentList.Arguments.Count: 2 }:
                        edits.Add((access.Name.Span, "Headers.Append"));
                        usesExtensions = true;
                        break;
                    case "Write" or "BinaryWrite" when call is { ArgumentList.Arguments: [{ RefKindKeyword.RawKind: 0, NameColon: null } argument] }:
                        var binary = access.Name.Identifier.ValueText == "BinaryWrite";
                        if (call.Parent is ExpressionStatementSyntax && InAsyncFunction(call) && (binary || IsString(argument.Expression)))
                        {
                            edits.Add((call.Span, binary ? $"await {on}.Body.WriteAsync({argument})" : $"await {on}.WriteAsync({argument})"));
                            usesExtensions |= !binary;
                        }
                        else
                        {
                            notes.Add($"{path}: line {Line(call)}: Response.{access.Name} is left: ASP.NET Core refuses synchronous body writes by "
                                      + (binary ? "default; in an async method, await Response.Body.WriteAsync(bytes)."
                                                : "default; in an async method, await Response.WriteAsync(text) with a string."));
                        }

                        break;
                }
            }

            // Headers.Append and WriteAsync(string) are extension methods there.
            if (usesExtensions && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [AspNetCoreHttp]) is { } usings)
            {
                edits.Add(usings);
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>
    /// Whether the innermost function around <paramref name="node"/> is <c>async</c> and <c>await</c> may go there: not
    /// in a <c>lock</c> or a query clause.
    /// </summary>
    private static bool InAsyncFunction(SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            switch (ancestor)
            {
                case LockStatementSyntax or QueryExpressionSyntax:
                    return false;
                case AnonymousFunctionExpressionSyntax function:
                    return function.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword);
                case LocalFunctionStatementSyntax local:
                    return local.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case MethodDeclarationSyntax method:
                    return method.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case MemberDeclarationSyntax:
                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// An expression the syntax shows is a string: a string literal, an interpolated string, a <c>ToString()</c> call, a
    /// <c>+</c> with a string on one side, or a name the enclosing member or type declares as <c>string</c>.
    /// </summary>
    private static bool IsString(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.StringLiteralExpression),
        InterpolatedStringExpressionSyntax => true,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToString" }, ArgumentList.Arguments.Count: 0 } => true,
        BinaryExpressionSyntax add when add.IsKind(SyntaxKind.AddExpression) => IsString(add.Left) || IsString(add.Right),
        ParenthesizedExpressionSyntax parenthesized => IsString(parenthesized.Expression),
        IdentifierNameSyntax name => DeclaredString(name),
        _ => false,
    };

    /// <summary>A parameter or local of the enclosing member, or a field or property of the enclosing type, declared <c>string</c>.</summary>
    private static bool DeclaredString(IdentifierNameSyntax name)
    {
        var id = name.Identifier.ValueText;
        var member = name.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        var type = name.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        var declarations = (member?.DescendantNodes() ?? []).Concat(type?.Members.Where(m => m is FieldDeclarationSyntax or PropertyDeclarationSyntax) ?? []);
        return declarations.Any(n => n switch
        {
            ParameterSyntax p => p.Identifier.ValueText == id && IsStringType(p.Type),
            VariableDeclarationSyntax v => v.Variables.Any(d => d.Identifier.ValueText == id)
                                           && (IsStringType(v.Type) || v.Type.IsVar && v.Variables.Any(d => d.Identifier.ValueText == id && d.Initializer?.Value is { } value && value != name && IsStringNoNames(value))),
            FieldDeclarationSyntax f => f.Declaration.Variables.Any(d => d.Identifier.ValueText == id) && IsStringType(f.Declaration.Type),
            PropertyDeclarationSyntax p => p.Identifier.ValueText == id && IsStringType(p.Type),
            _ => false,
        });
    }

    /// <summary><see cref="IsString"/> without name lookups, for a <c>var</c> initializer (no recursion through names).</summary>
    private static bool IsStringNoNames(ExpressionSyntax expression) => expression is not IdentifierNameSyntax && IsString(expression);

    private static bool IsStringType(TypeSyntax? type) =>
        type is PredefinedTypeSyntax predefined && predefined.Keyword.IsKind(SyntaxKind.StringKeyword)
        || type is IdentifierNameSyntax { Identifier.ValueText: "String" }
        || type is QualifiedNameSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "System" }, Right.Identifier.ValueText: "String" };

    /// <summary>The statement's whole line or lines, line break included, when nothing else is on them; else the statement.</summary>
    private static TextSpan WholeLine(string content, SyntaxNode statement)
    {
        var start = content.LastIndexOf('\n', Math.Max(statement.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', statement.Span.End);
        end = end < 0 ? content.Length : end + 1;
        return string.IsNullOrWhiteSpace(content[start..statement.SpanStart]) && string.IsNullOrWhiteSpace(content[statement.Span.End..end])
            ? TextSpan.FromBounds(start, end)
            : statement.Span;
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
