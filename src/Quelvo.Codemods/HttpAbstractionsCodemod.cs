using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Moves System.Web's abstractions to ASP.NET Core's types (ADR 0201, ADR 0203): <c>HttpContextBase</c> →
/// <c>HttpContext</c>, <c>HttpRequestBase</c> → <c>HttpRequest</c>, <c>HttpResponseBase</c> → <c>HttpResponse</c>,
/// <c>HttpSessionStateBase</c> → <c>ISession</c>, and the <c>Wrapper</c> types to the same. A wrapped context,
/// <c>new HttpContextWrapper(x)</c>, becomes <c>x</c>.
/// </summary>
/// <remarks>
/// <para>Only in a C# file that imports <c>System.Web</c> or names the types as <c>System.Web.X</c>, where they can only be
/// System.Web's. <c>using Microsoft.AspNetCore.Http;</c> is added when a type is renamed by its short name.</para>
/// <para>Only the types change. Members that differ (<c>Request.Url</c>, <c>Request.HttpMethod</c>, <c>Session["key"]</c>,
/// a fake context's overrides) then fail to compile where they are, for <c>request-members</c>,
/// <c>response-members</c> and the build → fix loop; that is the point of rewriting to native types over the
/// adapters. <c>Response.Redirect(url)</c> keeps its name but no longer ends the request, which replay checks.</para>
/// <para>Runs before <c>httpcontext-current-accessor</c>, so <c>new HttpContextWrapper(HttpContext.Current)</c> becomes
/// <c>HttpContext.Current</c> first and then its accessor.</para>
/// </remarks>
public sealed class HttpAbstractionsCodemod : ICodemod
{
    private const string AspNetCoreHttp = "Microsoft.AspNetCore.Http";

    internal static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["HttpContextBase"] = "HttpContext",
        ["HttpRequestBase"] = "HttpRequest",
        ["HttpResponseBase"] = "HttpResponse",
        ["HttpSessionStateBase"] = "ISession",
        ["HttpContextWrapper"] = "HttpContext",
        ["HttpRequestWrapper"] = "HttpRequest",
        ["HttpResponseWrapper"] = "HttpResponse",
    };

    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal) { "HttpContextWrapper", "HttpRequestWrapper", "HttpResponseWrapper" };

    public string Name => "http-abstractions";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("System.Web", StringComparison.Ordinal)
        && Types.Keys.Any(t => file.Content.Contains(t, StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var root = CSharpSyntaxTree.ParseText(file.Content).GetRoot();
        var importsSystemWeb = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Any(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() == "System.Web");
        var rewriter = new Rewriter(importsSystemWeb);
        var rewritten = rewriter.Visit(root);
        if (!rewriter.Changed)
        {
            return file;
        }

        var content = rewritten.ToFullString();
        if (rewriter.ShortNames
            && ConstructorInjection.AddUsings(CSharpSyntaxTree.ParseText(content).GetRoot(), content, ConstructorInjection.NewlineOf(content), AspNetCoreHttp) is { } usings)
        {
            content = ConstructorInjection.ApplyEdits(content, [usings]);
        }

        return file with { Content = content };
    }

    private sealed class Rewriter(bool importsSystemWeb) : CSharpSyntaxRewriter
    {
        public bool Changed { get; private set; }

        public bool ShortNames { get; private set; }

        public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            if (TypeName(node.Type) is { } name && Wrappers.Contains(name) && node.ArgumentList?.Arguments.Count == 1 && node.Initializer is null)
            {
                var argument = (ExpressionSyntax)Visit(node.ArgumentList.Arguments[0].Expression)!;
                Changed = true;
                var bare = argument is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
                    or ElementAccessExpressionSyntax or ParenthesizedExpressionSyntax or ThisExpressionSyntax
                    ? argument.WithoutTrivia()
                    : SyntaxFactory.ParenthesizedExpression(argument.WithoutTrivia());
                return bare.WithLeadingTrivia(node.GetLeadingTrivia()).WithTrailingTrivia(node.GetTrailingTrivia());
            }

            return base.VisitObjectCreationExpression(node);
        }

        public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
        {
            if (node.Left.ToString() == "System.Web" && Types.TryGetValue(node.Right.Identifier.ValueText, out var type))
            {
                Changed = true;
                return SyntaxFactory.ParseName($"{AspNetCoreHttp}.{type}").WithTriviaFrom(node);
            }

            return base.VisitQualifiedName(node);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (importsSystemWeb
                && Types.TryGetValue(node.Identifier.ValueText, out var type)
                && node.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                && !(node.Parent is MemberAccessExpressionSyntax access && access.Name == node)
                && !(node.Parent is QualifiedNameSyntax qualified && qualified.Right == node))
            {
                Changed = true;
                ShortNames = true;
                return node.WithIdentifier(SyntaxFactory.Identifier(node.Identifier.LeadingTrivia, type, node.Identifier.TrailingTrivia));
            }

            return base.VisitIdentifierName(node);
        }

        private string? TypeName(TypeSyntax type) => type switch
        {
            IdentifierNameSyntax name when importsSystemWeb => name.Identifier.ValueText,
            QualifiedNameSyntax { Left: var left } qualified when left.ToString() == "System.Web" => qualified.Right.Identifier.ValueText,
            _ => null,
        };
    }
}
