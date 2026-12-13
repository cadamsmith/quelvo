using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Replaces the System.Web application cache (<c>HttpRuntime.Cache</c>, <c>HttpContext.Current.Cache</c>) with
/// <c>System.Runtime.Caching.MemoryCache.Default</c> (ADR 0094). Both are one cache per process, reachable from static
/// code, with string keys compared case-sensitively.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The indexer, <c>Get(key)</c> and <c>Remove(key)</c> keep their names and meaning: setting through the indexer
/// stores with no expiration on both.</item>
/// <item><c>Insert(key, value)</c> and <c>Insert(key, value, null)</c> → <c>Set(key, value, ObjectCache.InfiniteAbsoluteExpiration)</c>.</item>
/// <item><c>Insert(key, value, null, absolute, Cache.NoSlidingExpiration)</c> → <c>Set(key, value, absolute)</c>.</item>
/// <item><c>Insert(key, value, null, Cache.NoAbsoluteExpiration, sliding)</c> →
/// <c>Set(key, value, new CacheItemPolicy { SlidingExpiration = sliding })</c>.</item>
/// <item>A local <c>var cache = HttpRuntime.Cache;</c> becomes <c>MemoryCache.Default</c> when every use of it is one of
/// the above.</item>
/// </list>
/// The file gets <c>using System.Runtime.Caching;</c> and loses <c>using System.Web.Caching;</c> when nothing else in it
/// names that namespace; the project gets a <c>PackageReference</c> to <c>System.Runtime.Caching</c>.
/// <para>Left alone, failing to compile: dependencies, priorities and removal callbacks (the 6- and 7-argument
/// <c>Insert</c>), <c>Add</c> (it returns the existing item; <c>AddOrGetExisting</c> is the match, with a policy built by
/// hand), other members, a controller's <c>HttpContext.Cache</c> (an instance, where <c>IMemoryCache</c> is the
/// ASP.NET Core way), and files that import <c>Microsoft.Extensions.Caching.Memory</c>, where <c>MemoryCache</c> would be
/// ambiguous.</para>
/// <para>Runs on SDK-style projects (after <c>sdk-style-conversion</c>).</para>
/// </remarks>
public sealed partial class HttpRuntimeCacheCodemod : IProjectCodemod
{
    /// <summary>The runtime package release <c>binary-formatter-compat</c> pins too.</summary>
    internal const string CachingVersion = "10.0.16";

    private const string Package = "System.Runtime.Caching";
    private const string OldNamespace = "System.Web.Caching";
    private const string Default = "MemoryCache.Default";

    /// <summary>The types of <c>System.Web.Caching</c> code may name.</summary>
    private static readonly HashSet<string> OldNamespaceTypes = new(StringComparer.Ordinal)
    {
        "Cache", "CacheDependency", "SqlCacheDependency", "AggregateCacheDependency", "CacheItemPriority",
        "CacheItemRemovedCallback", "CacheItemRemovedReason", "CacheItemUpdateCallback", "CacheItemUpdateReason", "OutputCache",
    };

    public string Name => "httpruntime-cache-to-memorycache";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) => content.Contains(".Cache", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && Mentions(f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().ToList();
            if (usings.Any(u => u.Name?.ToString() == "Microsoft.Extensions.Caching.Memory"))
            {
                continue;
            }

            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var receiver in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(IsApplicationCache))
            {
                // var cache = HttpRuntime.Cache;
                if (receiver.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
                    && declarator.Parent?.Parent is LocalDeclarationStatementSyntax && declarator.FirstAncestorOrSelf<BlockSyntax>() is { } block)
                {
                    var uses = block.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == declarator.Identifier.ValueText).ToList();
                    var useEdits = uses.Select(Use).ToList();
                    if (useEdits.Count > 0 && useEdits.All(e => e is not null))
                    {
                        edits.Add((receiver.Span, Default));
                        edits.AddRange(useEdits.Select(e => e!.Value).Where(e => e.Span.Length > 0));
                    }

                    continue;
                }

                if (Use(receiver) is { } edit)
                {
                    edits.Add((receiver.Span, Default));
                    if (edit.Span.Length > 0)
                    {
                        edits.Add(edit);
                    }
                }
            }

            if (edits.Count == 0)
            {
                continue;
            }

            var newline = ConstructorInjection.NewlineOf(content);
            var stillNamed = root.DescendantNodes().OfType<SimpleNameSyntax>()
                .Where(n => OldNamespaceTypes.Contains(n.Identifier.ValueText) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
                .Any(n => !edits.Any(e => e.Span.Contains(n.Span)) && !IsCacheMember(n));
            if (!stillNamed && usings.FirstOrDefault(u => u.Name?.ToString() == OldNamespace) is { } old)
            {
                edits.Add(usings.Any(u => u.Name?.ToString() == Package) ? (WholeLine(content, old), "") : (old.Span, $"using {Package};"));
            }
            else if (ConstructorInjection.AddUsings(root, content, newline, Package) is { } add)
            {
                edits.Add(add);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits.Distinct());
        }

        if (files.Count > 0 && !PackageReferenceTo().IsMatch(project.ProjectText))
        {
            files[project.ProjectFile] = ProjectFilePackages.WithPackage(project.ProjectText, Package, CachingVersion);
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    /// <summary>
    /// The edit for one use of the cache: an empty span when the use stays as it is once the receiver is
    /// <c>MemoryCache.Default</c> (indexer, <c>Get</c>, <c>Remove</c>), the rewritten call for <c>Insert</c>, or null
    /// when the use has no exact match.
    /// </summary>
    private static (TextSpan Span, string Text)? Use(ExpressionSyntax receiver)
    {
        switch (receiver.Parent)
        {
            case ElementAccessExpressionSyntax element when element.Expression == receiver && element.ArgumentList.Arguments.Count == 1:
                return (new TextSpan(receiver.SpanStart, 0), "");

            case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member when member.Expression == receiver:
                var arguments = call.ArgumentList.Arguments;
                if (arguments.Any(a => a.NameColon is not null || !a.RefKindKeyword.IsKind(SyntaxKind.None)))
                {
                    return null;
                }

                switch (member.Name.Identifier.ValueText, arguments.Count)
                {
                    case ("Get" or "Remove", 1):
                        return (new TextSpan(receiver.SpanStart, 0), "");

                    case ("Insert", 2):
                    case ("Insert", 3) when IsNull(arguments[2].Expression):
                        return (TextSpan.FromBounds(member.Name.SpanStart, call.Span.End),
                            $"Set({arguments[0]}, {arguments[1]}, ObjectCache.InfiniteAbsoluteExpiration)");

                    case ("Insert", 5) when IsNull(arguments[2].Expression) && IsCacheConstant(arguments[4].Expression, "NoSlidingExpiration")
                                            && !IsCacheConstant(arguments[3].Expression, "NoAbsoluteExpiration"):
                        return (TextSpan.FromBounds(member.Name.SpanStart, call.Span.End), $"Set({arguments[0]}, {arguments[1]}, {arguments[3]})");

                    case ("Insert", 5) when IsNull(arguments[2].Expression) && IsCacheConstant(arguments[3].Expression, "NoAbsoluteExpiration")
                                            && !IsCacheConstant(arguments[4].Expression, "NoSlidingExpiration"):
                        return (TextSpan.FromBounds(member.Name.SpanStart, call.Span.End),
                            $"Set({arguments[0]}, {arguments[1]}, new CacheItemPolicy {{ SlidingExpiration = {arguments[4]} }})");
                }

                return null;

            default:
                return null;
        }
    }

    /// <summary><c>HttpRuntime.Cache</c> or <c>HttpContext.Current.Cache</c>, bare or with their namespace.</summary>
    private static bool IsApplicationCache(MemberAccessExpressionSyntax node) => node switch
    {
        { Name.Identifier.ValueText: "Cache", Expression: var on } => on switch
        {
            IdentifierNameSyntax { Identifier.ValueText: "HttpRuntime" } => true,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpRuntime", Expression: var ns } => ns.ToString() is "System.Web" or "global::System.Web",
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var context } => context switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } => true,
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: var ns } => ns.ToString() is "System.Web" or "global::System.Web",
                _ => false,
            },
            _ => false,
        },
        _ => false,
    };

    private static bool IsNull(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression);

    /// <summary><c>Cache.NoSlidingExpiration</c> or <c>Cache.NoAbsoluteExpiration</c>, bare or with its namespace.</summary>
    private static bool IsCacheConstant(ExpressionSyntax expression, string name) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member, Expression: var type } && member == name
        && type.ToString() is "Cache" or "System.Web.Caching.Cache" or "global::System.Web.Caching.Cache";

    /// <summary>The <c>Cache</c> of <c>HttpRuntime.Cache</c>: a member name, not the <c>System.Web.Caching.Cache</c> type.</summary>
    private static bool IsCacheMember(SimpleNameSyntax name) =>
        name.Parent is MemberAccessExpressionSyntax access && access.Name == name;

    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        return TextSpan.FromBounds(start, end < 0 ? content.Length : end + 1);
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<PackageReference\s+(?:Include|Update)\s*=\s*""System\.Runtime\.Caching""", RegexOptions.IgnoreCase)]
    private static partial Regex PackageReferenceTo();
}
