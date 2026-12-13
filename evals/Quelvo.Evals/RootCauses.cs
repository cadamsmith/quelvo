using System.Text.RegularExpressions;

namespace Quelvo.Evals;

/// <summary>A root cause and the entries it reaches (ADR 0201).</summary>
public sealed record RootCause(string Cause, IReadOnlyList<string> Entries, int Errors, int InTests);

/// <summary>
/// The bar for "Cover the common shapes" (ADR 0201): compiler errors keyed by root cause, the missing type, namespace or
/// member a message names, and counted by the entries they reach. A cause shared by <see cref="Shared"/> or more of the
/// manifest's <c>commonShapes</c> entries needs a codemod.
/// </summary>
public static partial class RootCauses
{
    public const int Shared = 3;

    /// <summary>
    /// The cause behind one error. Conversions and extension-method misses are keyed to the type the old code expects,
    /// the one a codemod replaces. CS7069 (a compiled reference whose signature names a System.Web type) is kept apart
    /// from the same type missing in source, because a source codemod can't fix it. A message that names nothing is its
    /// own cause. CS0012 (a compiled reference whose signature names a type in an assembly that isn't there, such as a
    /// vendor DLL built on MVC 5) is kept apart the same way (ADR 0213).
    /// </summary>
    public static string Of(string code, string message)
    {
        var match = code switch
        {
            "CS7069" => ReferenceClaim().Match(message),
            "CS0234" => MissingInNamespace().Match(message),
            "CS0246" or "CS0012" or "CS0308" => TypeName().Match(message),
            "CS0103" => Name().Match(message),
            "CS1503" => ConvertTo().Match(message),
            "CS1929" => Receiver().Match(message),
            "CS1061" or "CS0117" => Member().Match(message),
            _ => Match.Empty,
        };
        if (!match.Success)
        {
            return $"{code}: {message}";
        }

        return code switch
        {
            "CS7069" or "CS0012" => $"{Simple(match.Groups[1].Value)} (in a compiled reference)",
            "CS0234" => $"{match.Groups[2].Value}.{Simple(match.Groups[1].Value)}",
            "CS1061" or "CS0117" => $"{Simple(match.Groups[1].Value)}.{match.Groups[2].Value}",
            _ => Simple(match.Groups[1].Value),
        };
    }

    /// <summary>Every cause in <paramref name="entries"/>, the most entries first, then the most errors.</summary>
    public static IReadOnlyList<RootCause> Find(EvalRunSummary summary, IReadOnlySet<string> entries) =>
        [.. summary.Scores.Where(s => entries.Contains(s.Name))
            .SelectMany(s => s.Result.BuildErrors.Select(e => (s.Name, Cause: Of(e.Code, e.Message), Count: 1, InTests: 0))
                .Concat((s.Result.Hidden?.Groups ?? []).Select(g => (s.Name, Cause: Of(g.Code, g.Message), g.Count, g.InTests))))
            .GroupBy(x => x.Cause, StringComparer.Ordinal)
            .Select(g => new RootCause(g.Key, [.. g.Select(x => x.Name).Distinct().Order(StringComparer.Ordinal)], g.Sum(x => x.Count), g.Sum(x => x.InTests)))
            .OrderByDescending(c => c.Entries.Count).ThenByDescending(c => c.Errors).ThenBy(c => c.Cause, StringComparer.Ordinal)];

    /// <summary>A type without its namespace or type arguments: <c>System.Web.Mvc.UrlHelper</c> and <c>UrlHelper</c> are one cause.</summary>
    private static string Simple(string name)
    {
        var generic = name.IndexOf('<', StringComparison.Ordinal);
        if (generic >= 0)
        {
            name = name[..generic];
        }

        return name[(name.LastIndexOf('.') + 1)..];
    }

    [GeneratedRegex(@"^Reference to type '([^']+)' claims")]
    private static partial Regex ReferenceClaim();

    [GeneratedRegex(@"^The type or namespace name '([^']+)' does not exist in the namespace '([^']+)'")]
    private static partial Regex MissingInNamespace();

    [GeneratedRegex(@"^The (?:type or namespace name|type|non-generic type or method) '([^']+)'")]
    private static partial Regex TypeName();

    [GeneratedRegex(@"^The name '([^']+)' does not exist")]
    private static partial Regex Name();

    [GeneratedRegex(@"cannot convert from '[^']+' to '([^']+)'")]
    private static partial Regex ConvertTo();

    [GeneratedRegex(@"requires a receiver of type '([^']+)'")]
    private static partial Regex Receiver();

    [GeneratedRegex(@"^'([^']+)' does not contain a definition for '([^']+)'")]
    private static partial Regex Member();
}
