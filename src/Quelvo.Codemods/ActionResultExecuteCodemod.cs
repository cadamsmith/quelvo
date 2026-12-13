using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves a custom MVC 5 <c>ActionResult</c>'s <c>ExecuteResult(ControllerContext)</c> override to ASP.NET Core
/// (ADR 0120). A method that writes text becomes <c>async Task ExecuteResultAsync(ActionContext)</c> with
/// <c>await response.WriteAsync(...)</c>: Kestrel refuses synchronous writes, so a synchronous override would compile and
/// then throw on the first request. One that only sets the status or content type stays synchronous,
/// <c>ExecuteResult(ActionContext)</c>.
/// </summary>
/// <remarks>
/// <para>Only a class that derives from <c>ActionResult</c> itself, and only a body whose response use this codemod
/// knows, through <c>context.HttpContext.Response</c> or a local set to it: <c>ContentType</c>, <c>StatusCode</c> and
/// <c>BufferOutput</c> set, headers added (<c>AddHeader</c>, <c>AppendHeader</c>, <c>Headers.Append</c>),
/// <c>Charset = ""</c>, <c>Write(text)</c> as a statement, and the output stream passed on (<c>response-members</c> makes
/// <c>OutputStream</c> <c>Body</c>, with ADR 0170's note: code that writes to it synchronously throws). The context may
/// also be checked for null. Anything else (<c>End()</c>, <c>base.ExecuteResult</c>, another result's
/// <c>ExecuteResult</c>, a write in a lambda) leaves the method as it is, failing to compile.</para>
/// <para>System.Web buffered the response and sent the headers at the first flush, so a result could set them after
/// writing; ASP.NET Core sends them with the first write. A header, status or content type set after the first write
/// moves up to just before it, when it is a statement of the method's body that reads no local declared from there on;
/// otherwise the method is left.</para>
/// <para>System.Web added <c>; charset=utf-8</c> to the content type of a response that had text written through
/// <c>Write</c>, and sent <c>text/html</c> when none was set; ASP.NET Core sends the content type as set. So a method
/// that writes gets the charset added to each literal content type it sets, as recorded from the legacy app, or
/// <c>ContentType ??= "text/html; charset=utf-8"</c> before the first write when it sets none. <c>Charset = ""</c> told
/// System.Web to add no charset: it is dropped, and the content type is kept as set (<c>text/html</c> when none). A
/// method that writes after setting a content type known only at run time, with a charset, is left.</para>
/// </remarks>
public sealed class ActionResultExecuteCodemod : ICodemod
{
    private const string Charset = "; charset=utf-8";

    public string Name => "action-result-execute";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ExecuteResult(", StringComparison.Ordinal)
        && file.Content.Contains("ControllerContext", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();
        var async = false;
        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (Translate(method, content) is not { } translated)
            {
                continue;
            }

            edits.AddRange(translated.Edits);
            async |= translated.Async;
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var namespaces = async ? new[] { "System.Threading.Tasks", "Microsoft.AspNetCore.Http" } : [];
        if (namespaces.Length > 0 && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), namespaces) is { } usings)
        {
            edits.Add(usings);
        }

        var result = ConstructorInjection.ApplyEdits(content, edits);
        return result == content ? file : file with { Content = result };
    }

    private static (List<(TextSpan Span, string Text)> Edits, bool Async)? Translate(MethodDeclarationSyntax method, string content)
    {
        if (method is not
            {
                Identifier.ValueText: "ExecuteResult",
                Body: { } body,
                ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword },
                ParameterList.Parameters: [{ Type: { } parameterType } parameter],
                Parent: ClassDeclarationSyntax { BaseList.Types: [{ Type: var baseType }, ..] },
            }
            || !method.Modifiers.Any(SyntaxKind.OverrideKeyword)
            || SimpleName(parameterType) != "ControllerContext"
            || SimpleName(baseType) != "ActionResult")
        {
            return null;
        }

        var context = parameter.Identifier.ValueText;
        var uses = new Uses();

        // A local set to the response: var response = context.HttpContext.Response;
        foreach (var local in body.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (local.Initializer?.Value is MemberAccessExpressionSyntax value && IsResponse(value, context, uses.Responses))
            {
                uses.Responses.Add(local.Identifier.ValueText);
            }
        }

        foreach (var name in body.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            var text = name.Identifier.ValueText;
            if (text == context)
            {
                // A null check, or the start of context.HttpContext.Response.
                if (name.Parent is BinaryExpressionSyntax or IsPatternExpressionSyntax
                    || name.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Parent: MemberAccessExpressionSyntax http }
                       && http.Name.Identifier.ValueText == "Response" && Use(http, uses))
                {
                    continue;
                }

                return null;
            }

            if (uses.Responses.Contains(text))
            {
                if (name.Parent is MemberAccessExpressionSyntax access && access.Expression == name && Use(name, uses))
                {
                    continue;
                }

                return null;
            }
        }

        var edits = uses.Edits;
        if (uses.Writes.Count > 0)
        {
            var first = body.Statements.FirstOrDefault(s => uses.Writes.Any(w => s.Span.Contains(w.Span)));
            if (first is null)
            {
                return null;
            }

            // System.Web sent the headers when the response was flushed, so they could be set after a write; ASP.NET Core
            // sends them with the first write. Headers set after it move up to just before it, as statements of the body.
            var at = body.Statements.IndexOf(first);
            var firstWrite = uses.Writes.Min(w => w.SpanStart);
            var later = uses.Headers.Where(h => h.SpanStart > firstWrite).ToList();
            var declaredFromFirst = body.Statements.Skip(at).OfType<LocalDeclarationStatementSyntax>()
                .SelectMany(d => d.Declaration.Variables).Select(v => v.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            if (later.Any(h => h.Parent != body || h.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => declaredFromFirst.Contains(i.Identifier.ValueText))))
            {
                return null;
            }

            var moved = string.Concat(later.Select(h => h.ToFullString()));
            edits.AddRange(later.Select(h => (h.FullSpan, "")));

            var indent = ConstructorInjection.Indent(content, first);
            var newline = ConstructorInjection.NewlineOf(content);
            if (uses.NoCharset)
            {
                // Charset = "": System.Web sent the content type as set, as ASP.NET Core does.
                if (uses.ContentTypes.Count == 0)
                {
                    moved += $"{indent}{context}.HttpContext.Response.ContentType ??= \"text/html\";{newline}";
                }
            }
            else if (uses.ContentTypes.Count == 0)
            {
                // System.Web's default content type, with the charset it added to text written through Write.
                moved += $"{indent}{context}.HttpContext.Response.ContentType ??= \"text/html{Charset}\";{newline}";
            }
            else if (uses.ContentTypes.Any(c => !c.IsKind(SyntaxKind.StringLiteralExpression)))
            {
                // Only literal content types: the charset is added to each, as System.Web added it to the header.
                return null;
            }
            else
            {
                foreach (var literal in uses.ContentTypes.Cast<LiteralExpressionSyntax>().Where(l => !l.Token.ValueText.Contains("charset", StringComparison.OrdinalIgnoreCase)))
                {
                    edits.Add((literal.Span, SymbolDisplay.FormatLiteral(literal.Token.ValueText + Charset, quote: true)));
                }
            }

            if (moved.Length > 0)
            {
                // After the first write's own leading lines (a blank line, a comment), so they stay with it.
                var start = first.GetLeadingTrivia().Where(t => t.IsKind(SyntaxKind.EndOfLineTrivia)).Select(t => t.Span.End).DefaultIfEmpty(first.FullSpan.Start).Max();
                if (later.Count > 0)
                {
                    start = first.FullSpan.Start;
                }

                edits.Add((new TextSpan(start, 0), moved));
            }

            edits.Add((TextSpan.FromBounds(method.ReturnType.SpanStart, method.Identifier.Span.End), "async Task ExecuteResultAsync"));
        }

        edits.Add((parameterType.Span, "ActionContext"));
        return (edits, uses.Writes.Count > 0);
    }

    /// <summary>What the method does with the response.</summary>
    private sealed class Uses
    {
        public HashSet<string> Responses { get; } = new(StringComparer.Ordinal);

        public List<(TextSpan Span, string Text)> Edits { get; } = [];

        public List<InvocationExpressionSyntax> Writes { get; } = [];

        public List<ExpressionSyntax> ContentTypes { get; } = [];

        /// <summary>Statements that set headers, the status or the content type: sent before the body.</summary>
        public List<ExpressionStatementSyntax> Headers { get; } = [];

        /// <summary><c>Charset = ""</c> was set: no charset in the content type.</summary>
        public bool NoCharset { get; set; }
    }

    /// <summary>
    /// A use of the response that this codemod knows, given the node the response is (a local's name, or
    /// <c>context.HttpContext.Response</c>), with its edits: a header, status, content type or buffering set, a
    /// <c>Write</c> statement, <c>Charset = ""</c> (dropped), or the stream passed on (<c>response-members</c> makes
    /// <c>OutputStream</c> <c>Body</c> and notes it).
    /// </summary>
    private static bool Use(ExpressionSyntax response, Uses uses)
    {
        switch (response.Parent)
        {
            // The local's own initializer.
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } when uses.Responses.Contains(declarator.Identifier.ValueText):
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Charset" } member
                when member.Expression == response && member.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Right: LiteralExpressionSyntax { Token.ValueText: "" } } assignment
                     && assignment.Left == member && assignment.Parent is ExpressionStatementSyntax { Parent: BlockSyntax } charset:
                uses.NoCharset = true;
                uses.Edits.Add((charset.FullSpan, ""));
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ContentType" or "StatusCode" or "BufferOutput" } member
                when member.Expression == response && member.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment
                     && assignment.Left == member && assignment.Parent is ExpressionStatementSyntax statement:
                if (member.Name.Identifier.ValueText == "ContentType")
                {
                    uses.ContentTypes.Add(assignment.Right);
                }

                uses.Headers.Add(statement);
                return true;
            // AddHeader(n, v) and AppendHeader(n, v), or what response-members makes of them: Headers.Append(n, v).
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddHeader" or "AppendHeader" } member
                when member.Expression == response && member.Parent is InvocationExpressionSyntax { Parent: ExpressionStatementSyntax statement }:
                uses.Headers.Add(statement);
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Headers" } member
                when member.Expression == response && member.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Append" } append
                     && append.Parent is InvocationExpressionSyntax { Parent: ExpressionStatementSyntax statement }:
                uses.Headers.Add(statement);
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "OutputStream" or "Body" } member
                when member.Expression == response && member.Parent is ArgumentSyntax:
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Write" } write
                when write.Expression == response && write.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1, Parent: ExpressionStatementSyntax } call
                     && !call.Ancestors().Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax):
                uses.Writes.Add(call);
                uses.Edits.Add((call.Span, $"await {response}.WriteAsync{call.ArgumentList}"));
                return true;
            default:
                return false;
        }
    }

    /// <summary><c>context.HttpContext.Response</c>.</summary>
    private static bool IsResponse(MemberAccessExpressionSyntax access, string context, HashSet<string> responses) =>
        access is { Name.Identifier.ValueText: "Response", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: IdentifierNameSyntax target } }
        && target.Identifier.ValueText == context;

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };
}
