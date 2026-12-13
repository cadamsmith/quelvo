using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// A project's Web API convention routes, its <c>MapHttpRoute</c> calls (ADR 0075, 0114), read once for
/// <c>webapi2-controllers</c>, which puts them on the controllers, and <c>global-asax-program</c>, which then drops the calls.
/// </summary>
public static partial class WebApiRoutes
{
    /// <summary>
    /// <c>prefix/{controller}</c>, then <c>/{action}</c> if <see cref="Action"/>, then <c>/{id}</c> (optional) if
    /// <see cref="Id"/>. <see cref="Prefix"/> has no slashes at its ends and may be empty.
    /// </summary>
    public sealed record Template(string Prefix, bool Action, bool Id)
    {
        /// <summary>The template's literal segments and parameters, for telling whether two can match one URL.</summary>
        public IReadOnlyList<string?> Segments =>
        [
            .. Prefix.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => (string?)s.ToLowerInvariant()),
            null,
            .. Action ? [null] : Array.Empty<string?>(),
            .. Id ? [null] : Array.Empty<string?>(),
        ];

        public override string ToString() => (Prefix.Length > 0 ? Prefix + "/" : "") + "{controller}" + (Action ? "/{action}" : "") + (Id ? "/{id}" : "");
    }

    [GeneratedRegex(@"^(?<prefix>[^{}]*?)/?\{controller\}(?<action>/\{action\})?(?<id>/\{id\})?$")]
    private static partial Regex Form();

    /// <summary>
    /// Every <c>MapHttpRoute</c> template in the files, in path order, or null with the reason they cannot be put on the
    /// controllers. One template of the form <c>prefix/{controller}/{id}</c> is taken as it is (ADR 0075). Anything else
    /// (several templates, or <c>{action}</c>) must have literal templates, no defaults but
    /// <c>new { id = RouteParameter.Optional }</c> when it has <c>{id}</c>, no constraints or handler, and no two
    /// templates that can match one URL: Web API took the first that matched, and attribute routes have no order.
    /// </summary>
    public static (IReadOnlyList<Template>? Templates, string? Problem) Read(IEnumerable<SyntaxNode> roots)
    {
        var calls = roots.SelectMany(r => r.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapHttpRoute" })
            .ToList();
        if (calls.Count == 0)
        {
            return (null, "the project has no MapHttpRoute call, so the codemod cannot tell what URL Web API gave these actions");
        }

        var templates = new List<Template>();
        foreach (var call in calls)
        {
            var text = Argument(call, "routeTemplate", 1) is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
                ? literal.Token.ValueText
                : null;
            if (text is null)
            {
                return (null, "a MapHttpRoute template is not a string literal");
            }

            if (Form().Match(text) is not { Success: true } match)
            {
                return (null, $"the MapHttpRoute template \"{text}\" is not prefix/{{controller}}, then {{action}} and {{id}} if any");
            }

            var template = new Template(match.Groups["prefix"].Value.Trim('/'), match.Groups["action"].Success, match.Groups["id"].Success);
            if (calls.Count > 1 || template.Action || !template.Id)
            {
                if (Argument(call, "constraints", 3) is not null || Argument(call, "handler", 4) is not null)
                {
                    return (null, $"the MapHttpRoute template \"{text}\" has constraints or a handler");
                }

                if (!OnlyOptionalId(Argument(call, "defaults", 2), template.Id))
                {
                    return (null, $"the MapHttpRoute template \"{text}\" has defaults other than an optional id");
                }
            }

            templates.Add(template);
        }

        for (var i = 0; i < templates.Count; i++)
        {
            for (var j = i + 1; j < templates.Count; j++)
            {
                if (Overlap(templates[i], templates[j]))
                {
                    return (null, $"the MapHttpRoute templates \"{templates[i]}\" and \"{templates[j]}\" can match the same URL, and Web API took "
                                  + "the one registered first");
                }
            }
        }

        return (templates, null);
    }

    /// <summary>The argument by name, or by position when none is named before it.</summary>
    private static ExpressionSyntax? Argument(InvocationExpressionSyntax call, string name, int position)
    {
        var arguments = call.ArgumentList.Arguments;
        if (arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == name) is { } named)
        {
            return named.Expression;
        }

        return arguments.Count > position && arguments.Take(position + 1).All(a => a.NameColon is null) ? arguments[position].Expression : null;
    }

    /// <summary>No defaults when the template has no <c>{id}</c>; exactly <c>new { id = RouteParameter.Optional }</c> when it has.</summary>
    private static bool OnlyOptionalId(ExpressionSyntax? defaults, bool id) => defaults switch
    {
        null => !id ? true : false,
        AnonymousObjectCreationExpressionSyntax { Initializers: [var only] } => id
            && only.NameEquals?.Name.Identifier.ValueText == "id"
            && only.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Optional", Expression: var on }
            && on.ToString().EndsWith("RouteParameter", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Whether one URL can match both: a segment count both allow, at which no position holds two different literals.</summary>
    private static bool Overlap(Template a, Template b)
    {
        var first = a.Segments;
        var second = b.Segments;
        var lengths = Lengths(a).Intersect(Lengths(b));
        return lengths.Any(n => Enumerable.Range(0, n).All(i =>
            first[i] is null || second[i] is null || string.Equals(first[i], second[i], StringComparison.Ordinal)));
    }

    /// <summary>The segment counts a template matches: with and without its optional <c>{id}</c>.</summary>
    private static IEnumerable<int> Lengths(Template template) =>
        template.Id ? [template.Segments.Count - 1, template.Segments.Count] : [template.Segments.Count];
}
