using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's <c>new UrlHelper(requestContext)</c> becomes the URL helper ASP.NET Core's <c>IUrlHelperFactory</c> makes
/// for the request. <c>request-context-httpcontext</c> has already made the argument an <c>HttpContext</c>
/// (<c>x.RequestContext</c> → <c>x.HttpContext</c>, a <c>RequestContext</c> parameter → <c>HttpContext</c>).
/// </summary>
/// <remarks>
/// <para>ASP.NET Core's own <c>new UrlHelper(actionContext)</c> compiles, but under endpoint routing it throws "Could not
/// find an IRouter associated with the ActionContext" on its first use. The factory's helper generates links from the
/// endpoints, with the request's route values as ambient values, as MVC 5's did:</para>
/// <list type="bullet">
/// <item><c>new UrlHelper(c.HttpContext)</c>, where <c>c</c> is a parameter typed as an <c>ActionContext</c> (a
/// <c>ControllerContext</c>, <c>ViewContext</c> or filter context) →
/// <c>c.HttpContext.RequestServices.GetRequiredService&lt;IUrlHelperFactory&gt;().GetUrlHelper(c)</c>.</item>
/// <item>Another <c>new UrlHelper(e)</c> whose argument ends in <c>.HttpContext</c>, or is a name declared
/// <c>HttpContext</c> in the file → the same, with <c>new ActionContext(e, e.GetRouteData(), new ActionDescriptor())</c>.</item>
/// </list>
/// <para>Only an argument made of names and member accesses, which reads the same each time it is written. Left to
/// fail to compile: <c>new UrlHelper(requestContext, routes)</c>, <c>new UrlHelper(new RequestContext(...))</c> and
/// other arguments.</para>
/// </remarks>
public sealed class UrlHelperFactoryCodemod : ICodemod
{
    private static readonly HashSet<string> ActionContexts = new(StringComparer.Ordinal)
    {
        "ActionContext", "ControllerContext", "ViewContext", "ActionExecutingContext", "ActionExecutedContext",
        "ResultExecutingContext", "ResultExecutedContext", "AuthorizationFilterContext", "ExceptionContext",
    };

    public string Name => "url-helper-factory";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("UrlHelper(", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var declared = root.DescendantNodes().SelectMany(Declared).ToLookup(d => d.Name, d => d.Type, StringComparer.Ordinal);
        var edits = new List<(TextSpan Span, string Text)>();
        var usings = new SortedSet<string>(StringComparer.Ordinal) { "Microsoft.AspNetCore.Mvc.Routing", "Microsoft.Extensions.DependencyInjection" };
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (creation is not { ArgumentList.Arguments: [{ NameColon: null, RefKindKeyword.RawKind: 0, Expression: var argument }], Initializer: null }
                || SimpleName(creation.Type) != "UrlHelper" || !IsPlain(argument))
            {
                continue;
            }

            string actionContext;
            if (argument is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: IdentifierNameSyntax owner }
                && declared[owner.Identifier.ValueText].Any(ActionContexts.Contains))
            {
                actionContext = owner.Identifier.ValueText;
            }
            else if (argument is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext" }
                     || argument is IdentifierNameSyntax name && declared[name.Identifier.ValueText].Contains("HttpContext"))
            {
                actionContext = $"new ActionContext({argument}, {argument}.GetRouteData(), new ActionDescriptor())";
                usings.UnionWith(["Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Abstractions", "Microsoft.AspNetCore.Routing"]);
            }
            else
            {
                continue;
            }

            edits.Add((creation.Span, $"{argument}.RequestServices.GetRequiredService<IUrlHelperFactory>().GetUrlHelper({actionContext})"));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. usings]) is { } added)
        {
            edits.Add(added);
        }

        return file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    /// <summary>Names and member accesses only: no call, so writing it three times reads the same thing three times.</summary>
    private static bool IsPlain(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax or ThisExpressionSyntax => true,
        MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access => IsPlain(access.Expression),
        _ => false,
    };

    /// <summary>The names a node declares with a written type: parameters, locals, fields and properties.</summary>
    private static IEnumerable<(string Name, string Type)> Declared(SyntaxNode node) => node switch
    {
        ParameterSyntax { Type: { } type } parameter => [(parameter.Identifier.ValueText, SimpleName(type))],
        VariableDeclarationSyntax { Type: { IsVar: false } type } variables => variables.Variables.Select(v => (v.Identifier.ValueText, SimpleName(type))),
        PropertyDeclarationSyntax property => [(property.Identifier.ValueText, SimpleName(property.Type))],
        _ => [],
    };

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
        _ => type.ToString(),
    };
}
