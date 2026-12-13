using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// The members of MVC 5's filter contexts that ASP.NET Core's contexts name or reach differently, on a parameter typed as
/// one of them: <c>ActionExecutingContext</c>, <c>ActionExecutedContext</c>, <c>ResultExecutingContext</c>,
/// <c>ResultExecutedContext</c>, <c>AuthorizationFilterContext</c> (<c>AuthorizationContext</c> before
/// <c>filter-attribute-filter</c>) and <c>ExceptionContext</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>c.ActionParameters</c> → <c>c.ActionArguments</c> on an <c>ActionExecutingContext</c>: the same dictionary.</item>
/// <item><c>c.Controller.ControllerContext.RouteData</c> → <c>c.RouteData</c> on any of them: every ASP.NET Core filter
/// context is an <c>ActionContext</c> with the request's route data.</item>
/// <item><c>c.Controller.ViewBag</c>, <c>ViewData</c>, <c>TempData</c> and <c>ControllerContext</c> →
/// <c>((Controller)c.Controller).X</c> on an action or result context, whose <c>Controller</c> is an <c>object</c>.</item>
/// <item>An authorization or exception context has no controller in ASP.NET Core (authorization runs before one is made).
/// There a statement <c>c.Controller.TempData[key] = value;</c> writes to the request's temp data from
/// <c>ITempDataDictionaryFactory</c> and saves it in the next statement: a filter that ends the request (a redirect from
/// <c>OnAuthorization</c>) skips the filter that saves temp data, and the value would be lost.</item>
/// </list>
/// <para>Left to fail to compile: <c>ViewBag</c>, <c>ViewData</c> and other controller members on an authorization or
/// exception context, and a temp data write that is not a statement of its own in a block.</para>
/// </remarks>
public sealed class FilterContextMembersCodemod : ICodemod
{
    private static readonly HashSet<string> WithController = new(StringComparer.Ordinal)
    {
        "ActionExecutingContext", "ActionExecutedContext", "ResultExecutingContext", "ResultExecutedContext",
    };

    private static readonly HashSet<string> WithoutController = new(StringComparer.Ordinal)
    {
        "AuthorizationFilterContext", "AuthorizationContext", "ExceptionContext",
    };

    private static readonly HashSet<string> ControllerMembers = new(StringComparer.Ordinal) { "ViewBag", "ViewData", "TempData", "ControllerContext" };

    public string Name => "filter-context-members";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains(".ActionParameters", StringComparison.Ordinal) || file.Content.Contains(".Controller.", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var newline = ConstructorInjection.NewlineOf(content);
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var parameter in root.DescendantNodes().OfType<ParameterSyntax>())
        {
            var type = parameter.Type switch
            {
                QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => null,
            };
            var hasController = type is not null && WithController.Contains(type);
            if (type is null || !hasController && !WithoutController.Contains(type)
                || parameter.Parent?.Parent is not { } member || member is not (BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax))
            {
                continue;
            }

            var name = parameter.Identifier.ValueText;
            foreach (var use in member.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(i => i.Identifier.ValueText == name && i.Parent is MemberAccessExpressionSyntax m && m.Expression == i))
            {
                var access = (MemberAccessExpressionSyntax)use.Parent!;
                if (access.Name.Identifier.ValueText == "ActionParameters" && type == "ActionExecutingContext")
                {
                    edits.Add((access.Name.Span, "ActionArguments"));
                    continue;
                }

                if (access.Name.Identifier.ValueText != "Controller"
                    || access.Parent is not MemberAccessExpressionSyntax controllerMember || controllerMember.Expression != access)
                {
                    continue;
                }

                var what = controllerMember.Name.Identifier.ValueText;
                if (what == "ControllerContext" && controllerMember.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RouteData" } routeData
                    && routeData.Expression == controllerMember)
                {
                    edits.Add((routeData.Span, $"{name}.RouteData"));
                }
                else if (hasController && ControllerMembers.Contains(what))
                {
                    edits.Add((access.Span, $"((Controller){name}.Controller)"));
                    usings.Add("Microsoft.AspNetCore.Mvc");
                }
                else if (!hasController && what == "TempData"
                         && controllerMember.Parent is ElementAccessExpressionSyntax element && element.Expression == controllerMember
                         && element.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment && assignment.Left == element
                         && assignment.Parent is ExpressionStatementSyntax { Parent: BlockSyntax } statement)
                {
                    var tempData = $"{name}.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData({name}.HttpContext)";
                    edits.Add((controllerMember.Span, tempData));
                    edits.Add((new TextSpan(statement.Span.End, 0), $"{newline}{ConstructorInjection.Indent(content, statement)}{tempData}.Save();"));
                    usings.Add("Microsoft.AspNetCore.Mvc.ViewFeatures");
                    usings.Add("Microsoft.Extensions.DependencyInjection");
                }
            }
        }

        if (edits.Count == 0)
        {
            return file;
        }

        if (ConstructorInjection.AddUsings(root, content, newline, [.. usings]) is { } added)
        {
            edits.Add(added);
        }

        var result = ConstructorInjection.ApplyEdits(content, edits);
        return result == content ? file : file with { Content = result };
    }
}
