using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

public sealed partial class WebApi2ControllerCodemod
{
    private const string WebApiFilters = "System.Web.Http.Filters";

    /// <summary>
    /// A Web API exception filter (ADR 0115): a file whose one class derives from <c>System.Web.Http.Filters</c>'
    /// <c>ExceptionFilterAttribute</c> and overrides only <c>OnException(HttpActionExecutedContext c)</c>, reading of
    /// <c>c</c> only <c>c.Exception</c>, <c>c.ActionContext.ActionDescriptor.ActionName</c>, and setting
    /// <c>c.Response = c.Request.CreateResponse(status[, value])</c>. It becomes MVC's <c>ExceptionFilterAttribute</c> with
    /// <c>OnException(ExceptionContext c)</c>: <c>c.ActionDescriptor.RouteValues["action"]</c>, and
    /// <c>c.Result = new ObjectResult(value) { StatusCode = (int)status }</c> (or <c>new StatusCodeResult(...)</c>).
    /// Anything else leaves the file, with a note. Returns the new content, or null when the file is no such filter.
    /// </summary>
    private static string? ExceptionFilter(string path, string content, SyntaxNode root, List<string> notes)
    {
        var types = root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().ToList();
        if (types is not [ClassDeclarationSyntax type]
            || type.BaseList?.Types.FirstOrDefault()?.Type is not { } baseType
            || SimpleName(baseType) != "ExceptionFilterAttribute"
            || !(baseType is QualifiedNameSyntax q ? q.Left.ToString() == WebApiFilters : HasUsing(root, WebApiFilters)))
        {
            return null;
        }

        string Left(string why)
        {
            notes.Add($"{path}: line {Line(type)}: {type.Identifier.ValueText} is a Web API exception filter and is left: {why}. Rewrite it as an "
                      + "ASP.NET Core ExceptionFilterAttribute by hand (see the webapi2-to-controllers recipe).");
            return content;
        }

        var overrides = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Modifiers.Any(SyntaxKind.OverrideKeyword)).ToList();
        if (overrides is not [{ Identifier.ValueText: "OnException", ParameterList.Parameters: [var parameter], Body: { } body } method]
            || parameter.Type is null || SimpleName(parameter.Type) != "HttpActionExecutedContext")
        {
            return Left("it overrides more than OnException(HttpActionExecutedContext), or that has no block body");
        }

        var name = parameter.Identifier.ValueText;
        var edits = new List<(TextSpan Span, string Text)> { (parameter.Type.Span, "ExceptionContext") };

        // c.Response = c.Request.CreateResponse(status[, value]); as a statement.
        var responses = body.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(a => a.IsKind(SyntaxKind.SimpleAssignmentExpression)
                        && a.Parent is ExpressionStatementSyntax
                        && a.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response", Expression: IdentifierNameSyntax owner }
                        && owner.Identifier.ValueText == name
                        && a.Right is InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax
                            {
                                Name.Identifier.ValueText: "CreateResponse",
                                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request", Expression: IdentifierNameSyntax request },
                            },
                            ArgumentList.Arguments: [{ NameColon: null }] or [{ NameColon: null }, { NameColon: null }],
                        }
                        && request.Identifier.ValueText == name)
            .ToList();
        foreach (var assignment in responses)
        {
            var arguments = ((InvocationExpressionSyntax)assignment.Right).ArgumentList.Arguments;
            var status = arguments[0].Expression;
            var code = status is MemberAccessExpressionSyntax or IdentifierNameSyntax ? $"(int){status}" : $"(int)({status})";
            edits.Add((assignment.Span, arguments.Count == 2
                ? $"{name}.Result = new ObjectResult({arguments[1].Expression}) {{ StatusCode = {code} }}"
                : $"{name}.Result = new StatusCodeResult({code})"));
        }

        foreach (var use in body.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == name))
        {
            if (responses.Any(a => a.Span.Contains(use.Span)))
            {
                continue;
            }

            switch (use.Parent)
            {
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Exception" } access when access.Expression == use:
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionContext" } access
                    when access.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionDescriptor" } descriptor
                         && descriptor.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionName" } actionName:
                    edits.Add((actionName.Span, $"{name}.ActionDescriptor.RouteValues[\"action\"]"));
                    break;

                default:
                    ExpressionSyntax chain = use;
                    while (chain.Parent is MemberAccessExpressionSyntax outer && outer.Expression == chain)
                    {
                        chain = outer;
                    }

                    return Left($"line {Line(use)} reads `{chain}`, which has no ASP.NET Core counterpart the codemod knows");
            }
        }

        var objectResult = responses.Count > 0;
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)).ToList();
        foreach (var directive in usings.Where(u => u.Name?.ToString() == WebApiFilters))
        {
            edits.Add((directive.Name!.Span, "Microsoft.AspNetCore.Mvc.Filters"));
        }

        if (baseType is QualifiedNameSyntax)
        {
            edits.Add((baseType.Span, "Microsoft.AspNetCore.Mvc.Filters.ExceptionFilterAttribute"));
        }

        if (objectResult && !usings.Any(u => u.Name?.ToString() == AspNetCoreMvc)
            && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), AspNetCoreMvc) is { } add)
        {
            edits.Add(add);
        }

        return ConstructorInjection.ApplyEdits(content, edits);
    }

    private static bool HasUsing(SyntaxNode root, string name) =>
        root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias is null && u.Name?.ToString() == name);
}
