using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's <c>RequestContext</c> (an <c>HttpContextBase</c> and the request's <c>RouteData</c>) becomes ASP.NET Core's
/// <c>HttpContext</c>, which carries both (ADR 0214, following ADR 0201's native types for libraries).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>RequestContext</c> as a type, in a file that imports <c>System.Web.Routing</c>, → <c>HttpContext</c>;
/// <c>System.Web.Routing.RequestContext</c> written out → <c>Microsoft.AspNetCore.Http.HttpContext</c>.</item>
/// <item>On a name declared with that type in the file (a parameter, local, field or property): <c>rc.HttpContext</c>
/// → <c>rc</c>, <c>rc.RouteData</c> → <c>rc.GetRouteData()</c>.</item>
/// <item>The hop to it from MVC's contexts: <c>x.RequestContext</c> → <c>x.HttpContext</c>,
/// <c>x.RequestContext.HttpContext</c> → <c>x.HttpContext</c> and <c>x.RequestContext.RouteData</c> →
/// <c>x.RouteData</c>. ASP.NET Core's <c>ControllerContext</c>, <c>ViewContext</c> and filter contexts have both. On a
/// request (<c>Request</c>, <c>request</c>, <c>_httpRequest</c>) the route data is <c>x.HttpContext.GetRouteData()</c>;
/// on a URL helper (<c>Url</c>, <c>url</c>, <c>urlHelper</c>) the hop goes through <c>x.ActionContext</c>.</item>
/// </list>
/// <para>Left to fail to compile: <c>new RequestContext(...)</c>, whose route data can differ from the request's, so
/// no <c>HttpContext</c> stands in for it; a class deriving from it; <c>typeof(RequestContext)</c>; and a method whose
/// retyped parameters would collide with an overload that already takes <c>HttpContext</c>. A file that also imports
/// Web API (<c>System.Web.Http</c>), whose <c>RequestContext</c> is another type, is left whole.</para>
/// </remarks>
public sealed class RequestContextHttpContextCodemod : ICodemod
{
    private const string OldType = "RequestContext";
    private const string NewType = "HttpContext";
    private const string HttpNamespace = "Microsoft.AspNetCore.Http";
    private const string RoutingNamespace = "Microsoft.AspNetCore.Routing";

    public string Name => "request-context-http-context";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains(OldType, StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .Select(u => u.Name?.ToString() ?? "")
            .ToList();
        if (usings.Any(u => u == "System.Web.Http" || u.StartsWith("System.Web.Http.", StringComparison.Ordinal)))
        {
            return file;
        }

        var routing = usings.Contains("System.Web.Routing");
        var web = routing || usings.Any(u => u is "System.Web" or HttpNamespace
            || u == "System.Web.Mvc" || u.StartsWith("System.Web.Mvc.", StringComparison.Ordinal)
            || u == "Microsoft.AspNetCore.Mvc" || u.StartsWith("Microsoft.AspNetCore.Mvc.", StringComparison.Ordinal));
        var edits = new List<(TextSpan Span, string Text)>();
        var needHttp = false;
        var needRouting = false;

        // 1. The type.
        var tracked = new HashSet<SyntaxNode>();
        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.ValueText == OldType))
        {
            if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
            {
                if (qualified.Left.ToString() is "System.Web.Routing" && IsTypeUse(qualified) && !Collides(qualified))
                {
                    edits.Add((qualified.Span, $"{HttpNamespace}.{NewType}"));
                    Track(qualified, tracked);
                }

                continue;
            }

            if (routing && IsTypeUse(name) && !Collides(name))
            {
                edits.Add((name.Span, NewType));
                needHttp = true;
                Track(name, tracked);
            }
        }

        if (!web && edits.Count == 0)
        {
            return file;
        }

        // A local set from a hop: var rc = filterContext.RequestContext;
        foreach (var declarator in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (web && declarator.Parent is VariableDeclarationSyntax { Type.IsVar: true }
                && declarator.Initializer?.Value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: OldType } hop
                && Receiver(hop.Expression) is not Kind.None)
            {
                tracked.Add(declarator);
            }
        }

        // 2. Members, on a tracked name or through the hop.
        foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            var member = access.Name.Identifier.ValueText;
            if (Declaration(access.Expression) is { } declaration && tracked.Contains(declaration))
            {
                if (member == "HttpContext")
                {
                    edits.Add((TextSpan.FromBounds(access.Expression.Span.End, access.Span.End), ""));
                }
                else if (member == "RouteData" && !IsAssigned(access))
                {
                    edits.Add((access.Name.Span, "GetRouteData()"));
                    needRouting = true;
                }

                continue;
            }

            var kind = web && member == OldType ? Receiver(access.Expression) : Kind.None;
            if (kind == Kind.None)
            {
                continue;
            }

            var next = access.Parent is MemberAccessExpressionSyntax outer && outer.Expression == access ? outer : null;
            var through = kind == Kind.Url ? "ActionContext." : "";
            switch (next?.Name.Identifier.ValueText)
            {
                case "HttpContext":
                    edits.Add((TextSpan.FromBounds(access.Name.SpanStart, next.Span.End), $"{through}HttpContext"));
                    break;
                case "RouteData" when kind == Kind.Request:
                    edits.Add((TextSpan.FromBounds(access.Name.SpanStart, next.Span.End), "HttpContext.GetRouteData()"));
                    needRouting = true;
                    break;
                case "RouteData":
                    edits.Add((TextSpan.FromBounds(access.Name.SpanStart, next.Span.End), $"{through}RouteData"));
                    break;
                default:
                    edits.Add((access.Name.Span, $"{through}HttpContext"));
                    break;
            }
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var namespaces = new List<string>();
        if (needHttp)
        {
            namespaces.Add(HttpNamespace);
        }

        if (needRouting)
        {
            namespaces.Add(RoutingNamespace);
        }

        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } add)
        {
            edits.Add(add);
        }

        return file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    private enum Kind
    {
        None,
        Context,
        Request,
        Url,
    }

    /// <summary>What a <c>.RequestContext</c> is read from, by the receiver's last name, the way MVC code names them.</summary>
    private static Kind Receiver(ExpressionSyntax receiver)
    {
        var name = receiver switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => null,
        };
        if (name is null || receiver is ThisExpressionSyntax or BaseExpressionSyntax)
        {
            return Kind.None;
        }

        var bare = name.TrimStart('_');
        if (bare.Equals("url", StringComparison.OrdinalIgnoreCase) || bare.Equals("urlHelper", StringComparison.OrdinalIgnoreCase))
        {
            return Kind.Url;
        }

        if (bare.EndsWith("request", StringComparison.OrdinalIgnoreCase))
        {
            return Kind.Request;
        }

        return bare.EndsWith("context", StringComparison.OrdinalIgnoreCase) ? Kind.Context : Kind.None;
    }

    /// <summary>
    /// The declaration a name (<c>rc</c> or <c>this._rc</c>) refers to: the nearest parameter, local, field or property
    /// by that name in the scopes around it, or null.
    /// </summary>
    private static SyntaxNode? Declaration(ExpressionSyntax expression)
    {
        var (name, membersOnly) = expression switch
        {
            IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, false),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax member } => (member.Identifier.ValueText, true),
            _ => (null, false),
        };
        if (name is null)
        {
            return null;
        }

        foreach (var scope in expression.Ancestors())
        {
            SyntaxNode? found = null;
            if (!membersOnly)
            {
                found = scope switch
                {
                    BaseMethodDeclarationSyntax method => Parameter(method.ParameterList, name),
                    LocalFunctionStatementSyntax function => Parameter(function.ParameterList, name),
                    ParenthesizedLambdaExpressionSyntax lambda => Parameter(lambda.ParameterList, name),
                    SimpleLambdaExpressionSyntax lambda when lambda.Parameter.Identifier.ValueText == name => lambda.Parameter,
                    BlockSyntax block => block.Statements.OfType<LocalDeclarationStatementSyntax>()
                        .SelectMany(d => d.Declaration.Variables).FirstOrDefault(v => v.Identifier.ValueText == name),
                    ForStatementSyntax loop => loop.Declaration?.Variables.FirstOrDefault(v => v.Identifier.ValueText == name),
                    UsingStatementSyntax @using => @using.Declaration?.Variables.FirstOrDefault(v => v.Identifier.ValueText == name),
                    ForEachStatementSyntax loop when loop.Identifier.ValueText == name => loop,
                    CatchClauseSyntax { Declaration: { } caught } when caught.Identifier.ValueText == name => caught,
                    _ => null,
                };
            }

            if (found is null && scope is TypeDeclarationSyntax type)
            {
                found = type.Members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables)
                    .FirstOrDefault(v => v.Identifier.ValueText == name)
                    ?? (SyntaxNode?)type.Members.OfType<PropertyDeclarationSyntax>().FirstOrDefault(p => p.Identifier.ValueText == name);
                return found;
            }

            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static ParameterSyntax? Parameter(ParameterListSyntax? list, string name) =>
        list?.Parameters.FirstOrDefault(p => p.Identifier.ValueText == name);

    private static bool IsAssigned(ExpressionSyntax access) =>
        access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access;

    /// <summary>A type in a declaration, cast or type argument: not a construction, a base type, a typeof, a using or a static member's receiver.</summary>
    private static bool IsTypeUse(NameSyntax name) =>
        SyntaxFacts.IsInTypeOnlyContext(name)
        && name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
        && name.Parent is not (QualifiedNameSyntax or SimpleBaseTypeSyntax or ObjectCreationExpressionSyntax or TypeOfExpressionSyntax);

    /// <summary>
    /// A parameter type whose method has an overload in the same type taking <c>HttpContext</c> (or
    /// <c>HttpContextBase</c>) at the same position: retyped, the two would collide, or one would call itself.
    /// </summary>
    private static bool Collides(NameSyntax type)
    {
        if (type.Parent is not ParameterSyntax parameter
            || parameter.Parent is not ParameterListSyntax { Parent: BaseMethodDeclarationSyntax method } list)
        {
            return false;
        }

        var index = list.Parameters.IndexOf(parameter);
        var name = (method as MethodDeclarationSyntax)?.Identifier.ValueText;
        return method.Parent is TypeDeclarationSyntax owner
            && owner.Members.OfType<BaseMethodDeclarationSyntax>().Any(other =>
                other != method
                && (other as MethodDeclarationSyntax)?.Identifier.ValueText == name
                && other.ParameterList.Parameters.Count == list.Parameters.Count
                && other.ParameterList.Parameters[index].Type is { } otherType
                && ConstructorInjection.SimpleName(otherType) is "HttpContext" or "HttpContextBase");
    }

    /// <summary>The name declared with the type: a parameter, a local or field, or a property.</summary>
    private static void Track(NameSyntax type, HashSet<SyntaxNode> tracked)
    {
        switch (type.Parent)
        {
            case ParameterSyntax parameter:
                tracked.Add(parameter);
                break;
            case VariableDeclarationSyntax declaration:
                tracked.UnionWith(declaration.Variables);
                break;
            case PropertyDeclarationSyntax property:
                tracked.Add(property);
                break;
        }
    }
}
