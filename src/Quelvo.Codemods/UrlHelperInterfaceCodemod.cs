using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's <c>UrlHelper</c> as a type becomes ASP.NET Core's <c>IUrlHelper</c> (ADR 0201, ADR 0203): a controller's or
/// view's <c>Url</c> is an <c>IUrlHelper</c>, so extension methods declared <c>this UrlHelper url</c> and parameters,
/// fields and properties typed <c>UrlHelper</c> take what ASP.NET Core hands them.
/// </summary>
/// <remarks>
/// <para>Only in a C# file that imports <c>Microsoft.AspNetCore.Mvc</c> (after <c>mvc-api-moves</c>) or <c>System.Web.Mvc</c>.
/// <c>System.Web.Mvc.UrlHelper</c> written out becomes <c>Microsoft.AspNetCore.Mvc.IUrlHelper</c>.</para>
/// <para>Left to <c>url-helper-factory</c>: <c>new UrlHelper(requestContext)</c> (ASP.NET Core gets one from
/// <c>IUrlHelperFactory</c>). Left to fail to compile: its static members (<c>UrlHelper.GenerateUrl</c>), and a class deriving from it. Members
/// <c>IUrlHelper</c> lacks, such as <c>RouteCollection</c> or <c>RequestContext</c>, fail where they are used.</para>
/// </remarks>
public sealed class UrlHelperInterfaceCodemod : ICodemod
{
    private const string OldType = "UrlHelper";
    private const string NewType = "IUrlHelper";

    public string Name => "url-helper-interface";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains(OldType, StringComparison.Ordinal)
        && (file.Content.Contains("System.Web.Mvc", StringComparison.Ordinal) || file.Content.Contains("Microsoft.AspNetCore.Mvc", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var imports = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Any(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() is "System.Web.Mvc" or "Microsoft.AspNetCore.Mvc");
        var edits = new List<(Microsoft.CodeAnalysis.Text.TextSpan Span, string Text)>();
        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.ValueText == OldType))
        {
            if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
            {
                if (qualified.Left.ToString() is "System.Web.Mvc" && IsTypeUse(qualified))
                {
                    edits.Add((qualified.Span, $"Microsoft.AspNetCore.Mvc.{NewType}"));
                }

                continue;
            }

            if (imports && IsTypeUse(name))
            {
                edits.Add((name.Span, NewType));
            }
        }

        return edits.Count == 0 ? file : file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    /// <summary>A type in a declaration, cast or type argument: not a constructor call, a static member's receiver, a base type or a using.</summary>
    private static bool IsTypeUse(NameSyntax name) =>
        name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
        && name.Parent is not ObjectCreationExpressionSyntax
        && name.Parent is not SimpleBaseTypeSyntax
        && !(name.Parent is MemberAccessExpressionSyntax access && access.Expression == name)
        && !(name.Parent is MemberAccessExpressionSyntax nameAccess && nameAccess.Name == name);
}
