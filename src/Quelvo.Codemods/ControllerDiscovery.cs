using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Where MVC 5 / Web API 2 and ASP.NET Core disagree on what a controller is. Syntax only, no semantic model.
/// </summary>
/// <remarks>
/// MVC 5 and Web API 2 only take public, non-abstract classes whose name ends in "Controller".
/// ASP.NET Core also takes any public, non-abstract, non-generic class that derives from <c>Controller</c> or
/// <c>ControllerBase</c>, whatever its name. So a controller-derived class without the suffix is dead in the
/// legacy app and live after migration. Found in the eShop MVC hand migration (log entry 13, #26 rank 2).
/// </remarks>
public static class ControllerDiscovery
{
    private static readonly string[] ControllerBases = ["Controller", "ApiController", "AsyncController", "ControllerBase"];

    /// <summary>
    /// True for a top-level, public, non-abstract, non-generic class whose name does not end in "Controller", whose base
    /// class looks like a controller (one of the framework bases, or a name ending in "Controller" or
    /// "ControllerBase", such as <c>BaseController</c>), and that has neither <c>[NonController]</c> nor <c>[Controller]</c>.
    /// </summary>
    public static bool IsUnsuffixedController(ClassDeclarationSyntax type) =>
        type.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax
        && type.Modifiers.Any(SyntaxKind.PublicKeyword)
        && !type.Modifiers.Any(SyntaxKind.AbstractKeyword)
        && !type.Modifiers.Any(SyntaxKind.StaticKeyword)
        && type.TypeParameterList is null
        && !type.Identifier.ValueText.EndsWith("Controller", StringComparison.OrdinalIgnoreCase)
        && type.BaseList?.Types.FirstOrDefault() is { } baseType
        && IsControllerBaseName(SimpleName(baseType.Type))
        && !type.AttributeLists.SelectMany(l => l.Attributes)
            .Any(a => SimpleName(a.Name) is "NonController" or "NonControllerAttribute" or "Controller" or "ControllerAttribute");

    /// <summary>
    /// A framework base, or an app base named like one (<c>BaseController</c>, <c>AppControllerBase</c>).
    /// <c>IController</c>-style names are interfaces, not base classes.
    /// </summary>
    private static bool IsControllerBaseName(string name) =>
        ControllerBases.Contains(name)
        || ((name.EndsWith("Controller", StringComparison.Ordinal) || name.EndsWith("ControllerBase", StringComparison.Ordinal))
            && !(name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1])));

    /// <summary><c>System.Web.Mvc.Controller</c> → <c>Controller</c>; <c>BaseController&lt;T&gt;</c> → <c>BaseController</c>.</summary>
    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };
}
