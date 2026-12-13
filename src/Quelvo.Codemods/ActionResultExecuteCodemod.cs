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
/// knows: <c>ContentType</c> and <c>StatusCode</c> set, and <c>Write(text)</c> as a statement, through
/// <c>context.HttpContext.Response</c> or a local set to it. The context may also be checked for null. Anything else
/// (<c>OutputStream</c>, <c>End()</c>, <c>base.ExecuteResult</c>, another result's <c>ExecuteResult</c>) leaves the
/// method as it is, failing to compile.</para>
/// <para>System.Web added <c>; charset=utf-8</c> to the content type of a response that had text written through
/// <c>Write</c>; ASP.NET Core sends the content type as set. So a method that writes sets a literal content type
/// with that charset, as recorded from the legacy app. A method that writes without setting a literal content type
/// is left.</para>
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
            if (Translate(method) is not { } translated)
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

    private static (List<(TextSpan Span, string Text)> Edits, bool Async)? Translate(MethodDeclarationSyntax method)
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
        var responses = new HashSet<string>(StringComparer.Ordinal);
        var edits = new List<(TextSpan Span, string Text)>();
        var writes = 0;
        var contentTypes = new List<ExpressionSyntax>();

        // A local set to the response: var response = context.HttpContext.Response;
        foreach (var local in body.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (local.Initializer?.Value is MemberAccessExpressionSyntax value && IsResponse(value, context, responses))
            {
                responses.Add(local.Identifier.ValueText);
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
                       && http.Name.Identifier.ValueText == "Response" && Use(http, ref writes, contentTypes, edits, responses))
                {
                    continue;
                }

                return null;
            }

            if (responses.Contains(text))
            {
                if (name.Parent is MemberAccessExpressionSyntax access && access.Expression == name
                    && Use(name, ref writes, contentTypes, edits, responses))
                {
                    continue;
                }

                return null;
            }
        }

        if (writes > 0)
        {
            // Only literal content types: the charset is added to each, as System.Web added it to the header.
            if (contentTypes.Count == 0 || contentTypes.Any(c => !c.IsKind(SyntaxKind.StringLiteralExpression)))
            {
                return null;
            }

            foreach (var literal in contentTypes.Cast<LiteralExpressionSyntax>().Where(l => !l.Token.ValueText.Contains("charset", StringComparison.OrdinalIgnoreCase)))
            {
                edits.Add((literal.Span, SymbolDisplay.FormatLiteral(literal.Token.ValueText + Charset, quote: true)));
            }

            edits.Add((TextSpan.FromBounds(method.ReturnType.SpanStart, method.Identifier.Span.End), "async Task ExecuteResultAsync"));
        }

        edits.Add((parameterType.Span, "ActionContext"));
        return (edits, writes > 0);
    }

    /// <summary>
    /// A use of the response that this codemod knows, given the node the response is (a local's name, or
    /// <c>context.HttpContext.Response</c>), with its edits: a content type or status set, or a <c>Write</c> statement.
    /// </summary>
    private static bool Use(
        ExpressionSyntax response, ref int writes, List<ExpressionSyntax> contentTypes, List<(TextSpan Span, string Text)> edits, HashSet<string> responses)
    {
        switch (response.Parent)
        {
            // The local's own initializer.
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } when responses.Contains(declarator.Identifier.ValueText):
                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ContentType" or "StatusCode" } member
                when member.Expression == response && member.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment
                     && assignment.Left == member && assignment.Parent is ExpressionStatementSyntax:
                if (member.Name.Identifier.ValueText == "ContentType")
                {
                    contentTypes.Add(assignment.Right);
                }

                return true;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Write" } write
                when write.Expression == response && write.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1, Parent: ExpressionStatementSyntax } call
                     && !call.Ancestors().Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax):
                writes++;
                edits.Add((call.Span, $"await {response}.WriteAsync{call.ArgumentList}"));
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
