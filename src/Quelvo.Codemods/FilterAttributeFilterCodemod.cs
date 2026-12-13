using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// A hand-written MVC 5 filter, <c>: FilterAttribute, IActionFilter</c> (or <c>IAuthorizationFilter</c>,
/// <c>IResultFilter</c>, <c>IExceptionFilter</c>), becomes an ASP.NET Core filter attribute (ADR 0182). ASP.NET Core has
/// the same interfaces with the same methods, and the same context types but one: <c>AuthorizationContext</c> is
/// <c>AuthorizationFilterContext</c>. It has no <c>FilterAttribute</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>FilterAttribute</c> → <c>Attribute</c>.</item>
/// <item><c>FilterAttribute.Order</c> (default -1, lower first) → <c>IOrderedFilter</c> with <c>Order { get; set; } = -1</c>,
/// when the class reads <c>Order</c> or any use of it or of a subclass sets it (<c>[LanguageSeoCode(Order = 1)]</c>).
/// The app's own filters keep their order relative to each other.</item>
/// <item>A parameter typed <c>AuthorizationContext</c>, in the class or in a subclass in the project, → <c>AuthorizationFilterContext</c>.</item>
/// <item><c>c.RequestContext.HttpContext</c> on such a parameter → <c>c.HttpContext</c>.</item>
/// </list>
/// <para>The context's other members that ASP.NET Core lacks or types differently (<c>Controller</c>,
/// <c>HttpContextBase</c>'s members) are left to their own rewrites or to fail to compile. A class that uses
/// <c>AllowMultiple</c>, or declares its own <c>Order</c>, is left with a note.</para>
/// </remarks>
public sealed class FilterAttributeFilterCodemod : IProjectCodemod
{
    private const string Base = "FilterAttribute";
    private const string Authorization = "AuthorizationContext";
    private static readonly HashSet<string> Interfaces = new(StringComparer.Ordinal) { "IAuthorizationFilter", "IActionFilter", "IResultFilter", "IExceptionFilter" };

    public string Name => "filter-attribute-filter";

    public bool CanApply(ProjectSnapshot project) => project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Base, StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var classes = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Select(c => (s.Path, Type: c))).ToList();

        // Attribute names some use sets Order on: [LanguageSeoCode(Order = 1)].
        var ordered = sources.SelectMany(s => s.Root.DescendantNodes().OfType<AttributeSyntax>())
            .Where(a => a.ArgumentList?.Arguments.Any(x => x.NameEquals?.Name.Identifier.ValueText == "Order") == true)
            .Select(a => SimpleName(a.Name))
            .SelectMany(n => new[] { n, n + "Attribute" })
            .ToHashSet(StringComparer.Ordinal);

        var notes = new List<string>();
        var converted = new List<(string Path, ClassDeclarationSyntax Type, BaseTypeSyntax BaseType)>();
        foreach (var (path, type) in classes)
        {
            if (type.BaseList?.Types is not { Count: > 1 } types || !IsBase(types[0].Type)
                || !types.Skip(1).Any(r => Interfaces.Contains(SimpleName(r.Type))))
            {
                continue;
            }

            if (type.Members.Any(m => m is PropertyDeclarationSyntax { Identifier.ValueText: "Order" or "AllowMultiple" })
                // FilterAttribute.AllowMultiple, not [AttributeUsage(AllowMultiple = false)]'s named argument.
                || type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == "AllowMultiple" && i.Parent is not NameEqualsSyntax))
            {
                notes.Add($"{path}: {type.Identifier.ValueText} is left as a FilterAttribute: it declares Order or uses AllowMultiple. "
                          + "Make it an Attribute and its filter interfaces (IOrderedFilter for Order) by hand.");
                continue;
            }

            converted.Add((path, type, types[0]));
        }

        if (converted.Count == 0)
        {
            return notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var edits = new Dictionary<string, List<(TextSpan Span, string Text)>>(StringComparer.Ordinal);
        List<(TextSpan Span, string Text)> For(string path) => edits.TryGetValue(path, out var list) ? list : edits[path] = [];

        foreach (var (path, type, baseType) in converted)
        {
            var name = type.Identifier.ValueText;
            var subclasses = Subclasses(name, classes).ToList();
            // Set by a use, or read by the class itself (Order or this.Order, not other.Order).
            var needsOrder = ordered.Contains(name) || subclasses.Any(s => ordered.Contains(s.Type.Identifier.ValueText))
                             || type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == "Order"
                                 && (i.Parent is not MemberAccessExpressionSyntax access || access.Name != i || access.Expression is ThisExpressionSyntax));
            var list = For(path);
            list.Add((baseType.Span, "Attribute"));
            if (needsOrder)
            {
                list.Add((new TextSpan(type.BaseList!.Types.Last().Span.End, 0), ", IOrderedFilter"));
                var content = sources.First(s => s.Path == path).Content;
                var newline = ConstructorInjection.NewlineOf(content);
                var indent = type.Members.FirstOrDefault() is { } member ? Indent(member) : Indent(type) + "    ";
                list.Add((new TextSpan(type.OpenBraceToken.Span.End, 0),
                    $"{newline}{indent}/// <summary>MVC 5's FilterAttribute.Order, -1 unless set: lower runs first (ADR 0182).</summary>"
                    + $"{newline}{indent}public int Order {{ get; set; }} = -1;{newline}"));
            }

            notes.Add($"{path}: {name} is now an ASP.NET Core filter attribute (ADR 0182)"
                      + (needsOrder ? ", with IOrderedFilter's Order (-1 unless set, as FilterAttribute's was)" : "")
                      + ". Members of its filter context that ASP.NET Core lacks (Controller, HttpContextBase's) still need a hand.");
        }

        // AuthorizationContext parameters and RequestContext.HttpContext, in the converted classes and their subclasses.
        foreach (var (path, type) in converted.Select(c => (c.Path, c.Type)).Concat(converted.SelectMany(c => Subclasses(c.Type.Identifier.ValueText, classes))).Distinct())
        {
            var list = For(path);
            foreach (var parameter in type.DescendantNodes().OfType<ParameterSyntax>().Where(p => p.Type is { } t && SimpleName(t) == Authorization))
            {
                list.Add((parameter.Type!.Span, "AuthorizationFilterContext"));
            }

            var contexts = type.DescendantNodes().OfType<ParameterSyntax>()
                .Where(p => p.Type is { } t && SimpleName(t) is Authorization or "ActionExecutingContext" or "ActionExecutedContext"
                    or "ResultExecutingContext" or "ResultExecutedContext" or "ExceptionContext")
                .Select(p => p.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var access in type.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                if (access is { Name.Identifier.ValueText: "HttpContext", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RequestContext", Expression: IdentifierNameSyntax context } inner }
                    && contexts.Contains(context.Identifier.ValueText))
                {
                    list.Add((inner.Name.Span, "HttpContext"));
                    list.Add((TextSpan.FromBounds(inner.Name.Span.End, access.Name.Span.End), ""));
                }
            }
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, list) in edits.Where(e => e.Value.Count > 0))
        {
            var source = sources.First(s => s.Path == path);
            var all = list.Distinct().ToList();
            if (ConstructorInjection.AddUsings(source.Root, source.Content, ConstructorInjection.NewlineOf(source.Content), ["System", "Microsoft.AspNetCore.Mvc.Filters"]) is { } usings)
            {
                all.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(source.Content, all);
        }

        return new ProjectChanges(files, notes);
    }

    private static IEnumerable<(string Path, ClassDeclarationSyntax Type)> Subclasses(string name, List<(string Path, ClassDeclarationSyntax Type)> classes) =>
        classes.Where(c => c.Type.BaseList?.Types.FirstOrDefault() is { } first && SimpleName(first.Type) == name);

    private static bool IsBase(TypeSyntax type) =>
        type.ToString().Replace("global::", "", StringComparison.Ordinal) is Base or "System.Web.Mvc." + Base;

    private static string Indent(SyntaxNode node)
    {
        var whitespace = node.GetLeadingTrivia().LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia));
        return whitespace.IsKind(SyntaxKind.WhitespaceTrivia) ? whitespace.ToString() : "";
    }

    private static string SimpleName(SyntaxNode type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
