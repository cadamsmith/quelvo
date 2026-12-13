using Microsoft.CodeAnalysis;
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
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request" } access => IsContext(access.Expression),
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
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response" } access => IsContext(access.Expression),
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
        IdentifierNameSyntax name => Declares(name, (type, value) => IsType(type, "HttpContext") || value is not null && IsContext(value)),
        _ => false,
    };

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
