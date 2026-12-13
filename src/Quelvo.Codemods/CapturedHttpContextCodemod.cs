using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a class that reads <c>HttpContext.Current</c> the request it was made for, when every place that makes one
/// has an ASP.NET Core <c>HttpContext</c> parameter to pass (ADR 0110).
/// </summary>
/// <remarks>
/// <para>The shape is a value a request handler creates for later, such as a log4net property object that reads the
/// request when a log line is written: <c>LogicalThreadContext.Properties["requestinfo"] = new WebRequestInfo();</c>
/// in a middleware made from <c>Application_BeginRequest</c> (ADR 0080). The class gets a <c>context</c> field and a
/// constructor that sets it; each <c>new C()</c> passes the method's <c>HttpContext</c> parameter.</para>
/// <para>Each read becomes the field, with the request members that moved (ADR 0097):</para>
/// <list type="bullet">
/// <item><c>HttpContext.Current</c> → <c>context</c>.</item>
/// <item><c>HttpContext.Current.Request.RawUrl</c> → <c>context.Request.GetEncodedPathAndQuery()</c>.</item>
/// <item><c>…Request.Url</c> → <c>new Uri(context.Request.GetEncodedUrl())</c>.</item>
/// <item><c>…Request.UserAgent</c> → <c>(string)context.Request.Headers.UserAgent</c>, null when missing as before.</item>
/// </list>
/// <para><c>?.</c> on the context and its request goes: the context is the middleware's, never null, and ASP.NET Core's
/// <c>Request</c> is never null. Left, with a note: any other use of the context, a class with a base type, a
/// subclass, a constructor or a static read, and a <c>new C(...)</c> with arguments or without an <c>HttpContext</c>
/// parameter in reach. A class nothing in the project creates (a static helper, a service the container makes) is not
/// this shape, and is left silently: it fails to compile and says so.</para>
/// </remarks>
public sealed class CapturedHttpContextCodemod : IProjectCodemod
{
    private const string Field = "context";
    private const string HttpNamespace = "Microsoft.AspNetCore.Http";
    private const string ExtensionsNamespace = "Microsoft.AspNetCore.Http.Extensions";

    private static readonly Dictionary<string, (string Text, bool Extensions)> Chains = new(StringComparer.Ordinal)
    {
        [""] = (Field, false),
        [".Request.RawUrl"] = ($"{Field}.Request.GetEncodedPathAndQuery()", true),
        [".Request.Url"] = ($"new Uri({Field}.Request.GetEncodedUrl())", true),
        [".Request.UserAgent"] = ($"(string){Field}.Request.Headers.UserAgent", false),
    };

    public string Name => "httpcontext-current-captured";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("HttpContext.Current", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files
            .Where(f => IsSource(f.Key))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var edits = sources.ToDictionary(s => s.Path, _ => new List<(TextSpan Span, string Text)>(), StringComparer.Ordinal);
        var namespaces = sources.ToDictionary(s => s.Path, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var notes = new List<string>();

        foreach (var (path, content, root) in sources.Where(s => s.Content.Contains("HttpContext.Current", StringComparison.Ordinal)))
        {
            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                var reads = type.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                    .Where(m => IsCurrent(m) && m.FirstAncestorOrSelf<ClassDeclarationSyntax>() == type)
                    .ToList();
                if (reads.Count == 0)
                {
                    continue;
                }

                var name = type.Identifier.ValueText;
                var creations = sources
                    .SelectMany(s => s.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Select(c => (s.Path, Creation: c)))
                    .Where(c => SimpleName(c.Creation.Type) == name)
                    .ToList();
                if (creations.Count == 0)
                {
                    continue; // Not the shape (a value made per request): it fails to compile and says so.
                }

                var reason = Refusal(type, reads, creations, sources.Select(s => s.Root), out var chains, out var parameters);
                if (reason is not null)
                {
                    notes.Add($"{path}: {name} reads HttpContext.Current and is left: {reason}.");
                    continue;
                }

                foreach (var (node, chain) in chains)
                {
                    var (text, extensions) = Chains[chain];
                    var wrap = text != Field && node.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or ElementAccessExpressionSyntax or InvocationExpressionSyntax;
                    edits[path].Add((node.Span, wrap ? $"({text})" : text));
                    if (extensions)
                    {
                        namespaces[path].Add(ExtensionsNamespace);
                    }
                }

                namespaces[path].Add(HttpNamespace);
                edits[path].Add(Members(type, content));
                foreach (var ((creationPath, creation), parameter) in creations.Zip(parameters))
                {
                    edits[creationPath].Add((creation.ArgumentList!.Span, $"({parameter})"));
                }
            }
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root) in sources.Where(s => edits[s.Path].Count > 0))
        {
            var fileEdits = edits[path];
            if (namespaces[path].Count > 0
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [HttpNamespace, .. namespaces[path].Where(n => n != HttpNamespace)]) is { } usings)
            {
                fileEdits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, fileEdits);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, [.. notes.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Why <paramref name="type"/> cannot keep its request, or null with what to rewrite.</summary>
    private static string? Refusal(ClassDeclarationSyntax type, List<MemberAccessExpressionSyntax> reads,
        List<(string Path, ObjectCreationExpressionSyntax Creation)> creations, IEnumerable<SyntaxNode> roots,
        out List<(ExpressionSyntax Node, string Chain)> chains, out List<string> parameters)
    {
        chains = [];
        parameters = [];
        var name = type.Identifier.ValueText;
        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.PartialKeyword) || m.IsKind(SyntaxKind.AbstractKeyword))
            || type.BaseList is not null || type.TypeParameterList is not null)
        {
            return "it is static, partial, abstract, generic or has a base type";
        }

        if (type.Members.Any(m => m is ConstructorDeclarationSyntax))
        {
            return "it declares a constructor";
        }

        if (type.Members.Any(m => m switch
            {
                FieldDeclarationSyntax f => f.Declaration.Variables.Any(v => v.Identifier.ValueText == Field),
                PropertyDeclarationSyntax p => p.Identifier.ValueText == Field,
                MethodDeclarationSyntax method => method.Identifier.ValueText == Field,
                _ => false,
            }))
        {
            return $"it already has a member named {Field}";
        }

        if (roots.SelectMany(r => r.DescendantNodes().OfType<BaseTypeSyntax>()).Any(b => SimpleName(b.Type) == name))
        {
            return "another class derives from it";
        }

        foreach (var read in reads)
        {
            var member = read.FirstAncestorOrSelf<MemberDeclarationSyntax>();
            if (member is not (MethodDeclarationSyntax or PropertyDeclarationSyntax) || member.Modifiers.Any(SyntaxKind.StaticKeyword)
                || member.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText == Field)
                || member.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText == Field))
            {
                return "a static member, an initializer or a local named context reads it";
            }

            var (top, chain) = Chain(read);
            if (!Chains.ContainsKey(chain) || chain.Length == 0 && !IsNullCheck(top))
            {
                return $"`{top}` is not a read it rewrites (Request.RawUrl, Request.Url, Request.UserAgent, or a null check)";
            }

            chains.Add((top, chain));
        }

        foreach (var (path, creation) in creations)
        {
            if (creation.ArgumentList is not { Arguments.Count: 0 } || creation.Initializer is not null)
            {
                return $"{path} creates one with arguments or an initializer";
            }

            var parameter = creation.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault()?.ParameterList.Parameters
                .FirstOrDefault(p => AspNetCoreReceivers.IsType(p.Type, "HttpContext"));
            if (parameter is null)
            {
                return $"{path} creates one where no HttpContext parameter is in reach";
            }

            parameters.Add(parameter.Identifier.ValueText);
        }

        return null;
    }

    /// <summary>
    /// The whole member chain a read starts (<c>HttpContext.Current?.Request?.RawUrl</c>), and its members after
    /// <c>Current</c> with the <c>?</c> taken out (<c>.Request.RawUrl</c>).
    /// </summary>
    private static (ExpressionSyntax Top, string Chain) Chain(MemberAccessExpressionSyntax read)
    {
        ExpressionSyntax top = read;
        while (true)
        {
            switch (top.Parent)
            {
                case MemberAccessExpressionSyntax access when access.Expression == top:
                    top = access;
                    continue;
                case ConditionalAccessExpressionSyntax conditional when conditional.Expression == top:
                    top = conditional;
                    continue;
            }

            break;
        }

        var text = string.Concat(top.ToString().Where(c => !char.IsWhiteSpace(c) && c != '?'));
        var start = string.Concat(read.ToString().Where(c => !char.IsWhiteSpace(c)));
        return (top, text[start.Length..]);
    }

    private static bool IsNullCheck(ExpressionSyntax read) =>
        read.Parent is BinaryExpressionSyntax binary
        && (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression))
        && (binary.Left == read ? binary.Right : binary.Left).IsKind(SyntaxKind.NullLiteralExpression);

    private static bool IsCurrent(MemberAccessExpressionSyntax access) =>
        access is { Name.Identifier.ValueText: "Current" }
        && access.Expression.ToString() is "HttpContext" or "System.Web.HttpContext"
        && !(access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access);

    /// <summary>The field and the constructor that sets it, first in the class.</summary>
    private static (TextSpan Span, string Text) Members(ClassDeclarationSyntax type, string content)
    {
        var newline = ConstructorInjection.NewlineOf(content);
        var text = SourceText.From(content);
        var first = type.Members.FirstOrDefault();
        var indent = first is null
            ? Indentation(text, type.SpanStart) + "    "
            : Indentation(text, first.SpanStart);
        var inner = indent + "    ";
        var name = type.Identifier.ValueText;
        var members = string.Concat(
            $"{indent}private readonly HttpContext {Field};{newline}{newline}",
            $"{indent}public {name}(HttpContext {Field}){newline}",
            $"{indent}{{{newline}",
            $"{inner}this.{Field} = {Field};{newline}",
            $"{indent}}}{newline}",
            first is null ? "" : newline);
        var line = text.Lines.GetLineFromPosition(type.OpenBraceToken.SpanStart);
        return (new TextSpan(line.EndIncludingLineBreak, 0), members);
    }

    private static string Indentation(SourceText text, int position)
    {
        var line = text.Lines.GetLineFromPosition(position);
        var prefix = text.ToString(TextSpan.FromBounds(line.Start, position));
        return string.IsNullOrWhiteSpace(prefix) ? prefix : "";
    }

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
