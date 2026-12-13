using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Which expressions the syntax shows are ASP.NET Core's <c>HttpContext</c> or <c>HttpRequest</c>, in a library on the
/// shared framework (ADR 0097): used by the codemods that rewrite System.Web members there.
/// </summary>
internal static class AspNetCoreReceivers
{
    private const string AspNetCoreHttp = "Microsoft.AspNetCore.Http";

    /// <summary>
    /// <c>x.Request</c>, or a name the enclosing member declares as an <c>HttpRequest</c> parameter or local, or as a local
    /// initialized from <c>x.Request</c>.
    /// </summary>
    public static bool IsRequest(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request", Expression: ThisExpressionSyntax } access => InController(access),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request" } access => IsContext(access.Expression),
        IdentifierNameSyntax { Identifier.ValueText: "Request" } name when ControllerProperty(name) => true,
        IdentifierNameSyntax name => Declares(name, (type, value) => IsType(type, "HttpRequest")
            || value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request" } request && IsContext(request.Expression)),
        _ => false,
    };

    /// <summary>
    /// <c>x.Response</c> for a context <see cref="IsContext"/> accepts, or a name the enclosing member declares as an
    /// <c>HttpResponse</c> parameter or local, or as a local initialized from <c>x.Response</c>.
    /// </summary>
    public static bool IsResponse(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response", Expression: ThisExpressionSyntax } access => InController(access),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response" } access => IsContext(access.Expression),
        IdentifierNameSyntax { Identifier.ValueText: "Response" } name when ControllerProperty(name) => true,
        IdentifierNameSyntax name => Declares(name, (type, value) => IsType(type, "HttpResponse")
            || value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response" } response && IsContext(response.Expression)),
        _ => false,
    };

    /// <summary>
    /// ASP.NET Core's <c>HttpContext</c>: <c>CurrentHttpContext.Value</c> (ADR 0096), or a name the enclosing member
    /// declares as an <c>HttpContext</c> parameter or local, or as a local initialized from <c>CurrentHttpContext.Value</c>.
    /// Not <c>HttpContextBase</c>, and not an implicitly typed lambda parameter (a mock setup, say).
    /// </summary>
    public static bool IsContext(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value", Expression: IdentifierNameSyntax { Identifier.ValueText: "CurrentHttpContext" } } => true,
        // global::Ns.CurrentHttpContext.Value, where a file sees two holders (ADR 0228).
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value", Expression: QualifiedNameSyntax { Right.Identifier.ValueText: "CurrentHttpContext" } or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CurrentHttpContext" } } => true,
        // A controller's own HttpContext, and an MVC filter or action context's (ADR 0227).
        IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } name when ControllerProperty(name) => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: ThisExpressionSyntax } access => InController(access),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: IdentifierNameSyntax owner }
            when Declares(owner, (type, _) => type is not null && MvcContexts.Contains(SimpleTypeName(type))) => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: IdentifierNameSyntax { Identifier.ValueText: "ControllerContext" } owner }
            when ControllerProperty(owner) => true,
        IdentifierNameSyntax name => Declares(name, (type, value) => IsType(type, "HttpContext") || value is not null && IsContext(value)),
        _ => false,
    };

    /// <summary>ASP.NET Core MVC's contexts whose <c>HttpContext</c> is ASP.NET Core's.</summary>
    private static readonly HashSet<string> MvcContexts = new(StringComparer.Ordinal)
    {
        "ActionContext", "ControllerContext", "ActionExecutingContext", "ActionExecutedContext", "ResultExecutingContext",
        "ResultExecutedContext", "ExceptionContext", "AuthorizationFilterContext", "ResourceExecutingContext",
        "ResourceExecutedContext", "ViewContext", "FilterContext",
    };

    private static string SimpleTypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax q => q.Right.Identifier.ValueText,
        SimpleNameSyntax n => n.Identifier.ValueText,
        _ => type.ToString(),
    };

    [ThreadStatic]
    private static HashSet<string>? _controllers;

    /// <summary>
    /// For the scope's lifetime, the receivers count a controller's own <c>Request</c>, <c>Response</c> and
    /// <c>HttpContext</c> in the project's MVC controllers (ADR 0227): the classes whose base chain, through the project's
    /// own classes, reaches <c>Controller</c> or <c>ControllerBase</c>. Not one that reaches <c>ApiController</c>, or a base
    /// from a package (<c>UmbracoApiController</c>, <c>ODataController</c>): there <c>Request</c> may be an
    /// <c>HttpRequestMessage</c>.
    /// </summary>
    public static IDisposable Controllers(IEnumerable<string> sources)
    {
        var bases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (var type in CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (type.BaseList?.Types.FirstOrDefault()?.Type is { } baseType)
                {
                    bases.TryAdd(type.Identifier.ValueText, SimpleTypeName(baseType));
                }
            }
        }

        var controllers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in bases.Keys)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var current = name; seen.Add(current) && bases.TryGetValue(current, out var next); current = next)
            {
                if (next is "Controller" or "ControllerBase")
                {
                    controllers.Add(name);
                    break;
                }
            }
        }

        var previous = _controllers;
        _controllers = controllers;
        return new Restore(previous);
    }

    private sealed class Restore(HashSet<string>? previous) : IDisposable
    {
        public void Dispose() => _controllers = previous;
    }

    public static bool InController(SyntaxNode node) =>
        _controllers is { } controllers && node.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } type
        && controllers.Contains(type.Identifier.ValueText);

    /// <summary>A bare name that, in a controller, is its property of that name: not a parameter or local of the member.</summary>
    private static bool ControllerProperty(IdentifierNameSyntax name) =>
        InController(name) && !Declares(name, (_, _) => true)
        && !(name.Parent is MemberAccessExpressionSyntax parent && parent.Name == name);

    /// <summary>Whether the enclosing member declares <paramref name="name"/> as a parameter or local that passes <paramref name="test"/> (its type, its initializer).</summary>
    private static bool Declares(IdentifierNameSyntax name, Func<TypeSyntax?, ExpressionSyntax?, bool> test) =>
        name.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n => n switch
        {
            ParameterSyntax p => p.Identifier.ValueText == name.Identifier.ValueText && p.Type is not null && test(p.Type, null),
            VariableDeclarationSyntax v => v.Variables.Any(d => d.Identifier.ValueText == name.Identifier.ValueText
                                                                && d.Initializer?.Value != name && test(v.Type.IsVar ? null : v.Type, d.Initializer?.Value)),
            _ => false,
        }) == true;

    public static bool IsType(TypeSyntax? type, string name) => type switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText == name,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == name && qualified.Left.ToString() == AspNetCoreHttp,
        _ => false,
    };
}
