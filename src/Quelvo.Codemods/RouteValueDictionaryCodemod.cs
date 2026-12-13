using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves the <c>System.Web.Routing</c> types ASP.NET Core has by the same name in <c>Microsoft.AspNetCore.Routing</c>
/// (ADR 0162, widened by ADR 0202): <c>RouteValueDictionary</c>, <c>RouteData</c>, <c>RouteBase</c>, <c>Route</c>,
/// <c>RouteCollection</c>, <c>VirtualPathData</c>, <c>IRouteConstraint</c>, <c>IRouteHandler</c> and <c>RouteDirection</c>.
/// </summary>
/// <remarks>
/// <para><c>RouteValueDictionary</c> and <c>RouteData</c>'s values behave as in MVC 5: a string-keyed dictionary of objects
/// with case-insensitive keys. The others share a name and a role, not their members: a <c>Route</c>'s constructor or an
/// <c>IRouteConstraint.Match</c> then fails to compile where it differs, which points at the member to rewrite instead of
/// the whole type.</para>
/// <para>In a C# file that names only these types, <c>using System.Web.Routing;</c> becomes <c>using
/// Microsoft.AspNetCore.Routing;</c>. A file that also names one ASP.NET Core doesn't have (<c>RouteTable</c>,
/// <c>RequestContext</c>, <c>HttpMethodConstraint</c>, <c>StopRoutingHandler</c>) keeps its using, so the error points
/// there, and gets <c>using Microsoft.AspNetCore.Routing;</c> after it. A moved type written out in full,
/// <c>System.Web.Routing.RouteData</c>, is rewritten in any file.</para>
/// <para>The types are in ASP.NET Core's shared framework, which a web project has and a library gets from
/// <c>aspnetcore-framework-reference</c>.</para>
/// </remarks>
public sealed class RouteValueDictionaryCodemod : ICodemod
{
    private const string OldNamespace = "System.Web.Routing";
    private const string NewNamespace = "Microsoft.AspNetCore.Routing";

    /// <summary>The <c>System.Web.Routing</c> types <c>Microsoft.AspNetCore.Routing</c> has by the same name.</summary>
    internal static readonly HashSet<string> Moved = new(StringComparer.Ordinal)
    {
        "RouteValueDictionary", "RouteData", "RouteBase", "Route", "RouteCollection", "VirtualPathData", "IRouteConstraint",
        "IRouteHandler", "RouteDirection",
    };

    public string Name => "route-value-dictionary";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains(OldNamespace, StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();

        foreach (var qualified in root.DescendantNodes().OfType<QualifiedNameSyntax>()
                     .Where(q => Moved.Contains(q.Right.Identifier.ValueText) && q.Left.ToString() == OldNamespace
                         && q.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null))
        {
            edits.Add((qualified.Left.Span, NewNamespace));
        }

        var notMoved = GoneNamespaceUsingsCodemod.Namespaces[OldNamespace].Where(n => !Moved.Contains(n)).ToHashSet(StringComparer.Ordinal);
        var identifiers = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken) && t.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
            .Select(t => t.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        var allUsings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().ToList();
        var usings = allUsings
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() == OldNamespace)
            .ToList();
        if (usings.Count > 0 && Moved.Overlaps(identifiers))
        {
            var hasNew = allUsings.Any(u => u.Alias is null && u.Name?.ToString() == NewNamespace);
            var keepOld = notMoved.Overlaps(identifiers);
            foreach (var directive in usings)
            {
                if (keepOld)
                {
                    if (!hasNew)
                    {
                        // After the old using, on its own line with its indentation.
                        var lineStart = content.LastIndexOf('\n', Math.Max(directive.SpanStart - 1, 0)) + 1;
                        var indent = content[lineStart..directive.SpanStart];
                        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                        edits.Add((new TextSpan(directive.Span.End, 0), $"{newline}{(string.IsNullOrWhiteSpace(indent) ? indent : "")}using {NewNamespace};"));
                    }
                }
                else
                {
                    // Keep one using of the new namespace; a second would only warn (CS0105).
                    edits.Add(hasNew ? (WholeLine(content, directive), "") : (directive.Name!.Span, NewNamespace));
                }

                hasNew = true;
            }
        }

        return edits.Count == 0 ? file : file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = node.Span.End;
        while (end < content.Length && content[end] is ' ' or '\t' or '\r')
        {
            end++;
        }

        return string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]) && end < content.Length && content[end] == '\n'
            ? TextSpan.FromBounds(lineStart, end + 1)
            : node.Span;
    }
}
