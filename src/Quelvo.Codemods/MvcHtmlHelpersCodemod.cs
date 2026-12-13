using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves MVC 5 HTML helper extensions to ASP.NET Core (ADR 0161): the helper they extend and the HTML strings they
/// return.
/// </summary>
/// <remarks>
/// <para>In a C# file that imports <c>System.Web.Mvc</c> (it runs before <c>mvc-api-moves</c> changes that):</para>
/// <list type="bullet">
/// <item><c>this HtmlHelper h</c> → <c>this IHtmlHelper h</c>, and <c>this HtmlHelper&lt;T&gt;</c> → <c>this
/// IHtmlHelper&lt;T&gt;</c>. Views call helpers on <c>IHtmlHelper</c>; an extension on ASP.NET Core's concrete
/// <c>HtmlHelper</c> class would compile and never be found.</item>
/// <item><c>MvcHtmlString.Create(x)</c> → <c>new HtmlString(x)</c>, <c>MvcHtmlString.Empty</c> → <c>HtmlString.Empty</c>,
/// and the type <c>MvcHtmlString</c> → <c>HtmlString</c>. Razor writes both without encoding them.</item>
/// <item><c>IHtmlString</c> → <c>IHtmlContent</c>, as ADR 0098 does in libraries.</item>
/// </list>
/// <para>The file gets <c>using Microsoft.AspNetCore.Html;</c>, and <c>using Microsoft.AspNetCore.Mvc.Rendering;</c> when
/// a receiver changed. Left to fail to compile: <c>ToHtmlString()</c> (<c>HtmlString.Value</c> is the match) and other
/// <c>HtmlHelper</c> uses than an extension's receiver. A file that declares its own type of one of these names is left
/// alone.</para>
/// </remarks>
public sealed class MvcHtmlHelpersCodemod : ICodemod
{
    private static readonly HashSet<string> OwnTypes = new(StringComparer.Ordinal) { "MvcHtmlString", "HtmlString", "IHtmlString", "HtmlHelper", "IHtmlHelper" };

    /// <summary>MVC 5's static <c>HtmlHelper</c> members that ASP.NET Core's <c>HtmlHelper</c> has too (ADR 0213).</summary>
    private static readonly HashSet<string> CoreStatics = new(StringComparer.Ordinal)
    {
        "AnonymousObjectToHtmlAttributes", "ObjectToDictionary", "GetFormMethodString", "ValidationInputCssClassName",
        "ValidationInputValidCssClassName", "ValidationMessageCssClassName", "ValidationMessageValidCssClassName",
        "ValidationSummaryCssClassName", "ValidationSummaryValidCssClassName",
    };

    public string Name => "mvc-html-helpers";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("System.Web.Mvc", StringComparison.Ordinal)
        && (file.Content.Contains("MvcHtmlString", StringComparison.Ordinal) || file.Content.Contains("HtmlHelper", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var imported = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == "System.Web.Mvc");
        if (root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => OwnTypes.Contains(t.Identifier.ValueText)))
        {
            return file;
        }

        var edits = new List<(TextSpan Span, string Text)>();
        var receivers = false;

        // this HtmlHelper h, this HtmlHelper<T> h.
        foreach (var parameter in root.DescendantNodes().OfType<ParameterSyntax>()
                     .Where(p => imported && p.Modifiers.Any(SyntaxKind.ThisKeyword)))
        {
            var name = parameter.Type switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "HtmlHelper" } simple => simple.Identifier,
                GenericNameSyntax { Identifier.ValueText: "HtmlHelper", TypeArgumentList.Arguments.Count: 1 } generic => generic.Identifier,
                _ => default,
            };
            if (name != default)
            {
                edits.Add((name.Span, "IHtmlHelper"));
                receivers = true;
            }
        }

        // ADR 0213: HtmlHelper as any other type (a parameter, field, property, local, return or type argument) is the
        // view's helper too, so IHtmlHelper. Left: a base type, new HtmlHelper(...), typeof(HtmlHelper).
        var statics = false;
        if (imported)
        {
            foreach (var type in root.DescendantNodes().OfType<SimpleNameSyntax>()
                         .Where(n => n.Identifier.ValueText == "HtmlHelper" && n is IdentifierNameSyntax or GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 }))
            {
                if (type.Parent is MemberAccessExpressionSyntax { Expression: var owner, Name.Identifier.ValueText: var member } && owner == type)
                {
                    statics |= CoreStatics.Contains(member);
                    continue;
                }

                if (SyntaxFacts.IsInTypeOnlyContext(type)
                    && type.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                    && type.Parent is not (QualifiedNameSyntax or SimpleBaseTypeSyntax or ObjectCreationExpressionSyntax or TypeOfExpressionSyntax)
                    && !(type.Parent is ParameterSyntax parameter && parameter.Modifiers.Any(SyntaxKind.ThisKeyword)))
                {
                    edits.Add((type.Identifier.Span, "IHtmlHelper"));
                    receivers = true;
                }
            }
        }

        var strings = false;
        foreach (var node in root.DescendantNodes())
        {
            // System.Web.Mvc.MvcHtmlString written out, with or without the using.
            if (node is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MvcHtmlString" } qualified
                && Regex.Replace(qualified.Expression.ToString(), @"\s+", "") is "System.Web.Mvc" or "global::System.Web.Mvc")
            {
                if (qualified.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Create" } create
                    && create.Expression == qualified && create.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 })
                {
                    edits.Add((create.Span, "new HtmlString"));
                }
                else
                {
                    edits.Add((qualified.Span, "HtmlString"));
                }

                strings = true;
                continue;
            }

            if (node is QualifiedNameSyntax { Right.Identifier.ValueText: "MvcHtmlString" } typeName
                && node.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                && Regex.Replace(typeName.Left.ToString(), @"\s+", "") is "System.Web.Mvc" or "global::System.Web.Mvc")
            {
                edits.Add((typeName.Span, "HtmlString"));
                strings = true;
                continue;
            }

            if (!imported)
            {
                continue;
            }

            switch (node)
            {
                // MvcHtmlString.Create(x) → new HtmlString(x).
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Expression: IdentifierNameSyntax { Identifier.ValueText: "MvcHtmlString" },
                        Name.Identifier.ValueText: "Create",
                    } access,
                    ArgumentList.Arguments.Count: 1,
                }:
                    edits.Add((TextSpan.FromBounds(access.SpanStart, access.Span.End), "new HtmlString"));
                    strings = true;
                    break;
                case IdentifierNameSyntax { Identifier.ValueText: "MvcHtmlString" } type
                    when type.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                         && !(type.Parent is MemberAccessExpressionSyntax owner && owner.Name == type)
                         && !(type.Parent is QualifiedNameSyntax qualifier && qualifier.Right == type)
                         && !(type.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Create" } create
                              && create.Expression == type && create.Parent is InvocationExpressionSyntax):
                    edits.Add((type.Span, "HtmlString"));
                    strings = true;
                    break;
                case IdentifierNameSyntax { Identifier.ValueText: "IHtmlString" } type
                    when type.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                         && !(type.Parent is MemberAccessExpressionSyntax member && member.Name == type):
                    edits.Add((type.Span, "IHtmlContent"));
                    strings = true;
                    break;
            }
        }

        if (edits.Count == 0 && !statics)
        {
            return file;
        }

        var namespaces = new List<string>();
        if (strings)
        {
            namespaces.Add("Microsoft.AspNetCore.Html");
        }

        if (receivers)
        {
            namespaces.Add("Microsoft.AspNetCore.Mvc.Rendering");
        }

        if (statics)
        {
            namespaces.Add("Microsoft.AspNetCore.Mvc.ViewFeatures");
        }

        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } usings)
        {
            edits.Add(usings);
        }

        var rewritten = ConstructorInjection.ApplyEdits(content, edits);
        return rewritten == content ? file : file with { Content = rewritten };
    }
}
