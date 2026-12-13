using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// One known difference someone accepted for an app (ADR 0035). Every pattern is matched whole, with <c>*</c> for any
/// run of characters; a pattern left out matches anything.
/// </summary>
/// <param name="Field">The diff's field, as <c>header Cache-Control</c> or <c>body*</c>. Case is ignored.</param>
/// <param name="Path">The request's path without its query (<c>/bundles/*</c>), or with it when the pattern has a <c>?</c>. Case is ignored. A rule with a path never matches a database diff.</param>
/// <param name="Legacy">The legacy value. A side without a value (a header only the other sends) matches only a left-out pattern.</param>
/// <param name="Migrated">The migrated value, as <paramref name="Legacy"/>.</param>
/// <param name="Reason">Why the difference is acceptable. Required: it is printed with every diff it accepts.</param>
public sealed record AcceptRule(string Field, string? Path, string? Legacy, string? Migrated, string Reason);

/// <summary>A rule and how many diffs it accepted in one result.</summary>
public sealed record AcceptRuleUse(AcceptRule Rule, int Accepted);

/// <summary>The accept file of one app: known differences that do not make a replay unclean (ADR 0035).</summary>
public sealed class AcceptList
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly List<(AcceptRule Rule, Regex Field, Regex? Path, Regex? Legacy, Regex? Migrated)> rules;

    public AcceptList(IReadOnlyList<AcceptRule> rules)
    {
        this.rules = [];
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (string.IsNullOrWhiteSpace(rule.Field))
            {
                throw new InvalidDataException($"Accept rule {i + 1} has no field.");
            }

            if (string.IsNullOrWhiteSpace(rule.Reason))
            {
                throw new InvalidDataException($"Accept rule {i + 1} ({rule.Field}) has no reason: every accepted difference needs one.");
            }

            this.rules.Add((
                rule,
                Glob(rule.Field, ignoreCase: true),
                rule.Path is null ? null : Glob(rule.Path, ignoreCase: true),
                rule.Legacy is null ? null : Glob(rule.Legacy, ignoreCase: false),
                rule.Migrated is null ? null : Glob(rule.Migrated, ignoreCase: false)));
        }
    }

    public IReadOnlyList<AcceptRule> Rules => rules.Select(r => r.Rule).ToList();

    /// <summary>Reads an accept file: <c>{ "accept": [ { "field": ..., "reason": ... }, ... ] }</c>.</summary>
    /// <exception cref="InvalidDataException">The file is not a valid accept file.</exception>
    public static AcceptList Load(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException($"Accept file not found: {path}", ex);
        }

        return Parse(json, path);
    }

    public static AcceptList Parse(string json, string source = "accept file")
    {
        AcceptFile? file;
        try
        {
            file = JsonSerializer.Deserialize<AcceptFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{source} is not a valid accept file: {ex.Message}", ex);
        }

        if (file?.Accept is null)
        {
            throw new InvalidDataException($"{source} has no \"accept\" list.");
        }

        return new AcceptList(file.Accept);
    }

    /// <summary>
    /// The result with every meaningful diff that a rule matches marked <see cref="DiffClassification.Accepted"/>, with
    /// the first matching rule's reason, and how many diffs each rule accepted. Harmless diffs stay harmless. A
    /// <c>(more)</c> summary diff is never accepted: it stands for differences nobody has seen.
    /// </summary>
    public (ReplayResult Result, IReadOnlyList<AcceptRuleUse> Uses) Apply(ReplayResult result)
    {
        var counts = new int[rules.Count];
        var paths = result.Exchanges.ToDictionary(e => e.ExchangeId, e => e.PathAndQuery, StringComparer.Ordinal);
        var diffs = result.Diffs.Select(diff =>
        {
            if (diff.Classification != DiffClassification.Meaningful || diff.Field.EndsWith(" (more)", StringComparison.Ordinal))
            {
                return diff;
            }

            var pathAndQuery = paths.GetValueOrDefault(diff.ExchangeId);
            for (var i = 0; i < rules.Count; i++)
            {
                if (Matches(rules[i], diff, pathAndQuery))
                {
                    counts[i]++;
                    return diff with { Classification = DiffClassification.Accepted, Reason = rules[i].Rule.Reason };
                }
            }

            return diff;
        }).ToList();

        return (result with { Diffs = diffs }, rules.Select((r, i) => new AcceptRuleUse(r.Rule, counts[i])).ToList());
    }

    private static bool Matches(
        (AcceptRule Rule, Regex Field, Regex? Path, Regex? Legacy, Regex? Migrated) rule, Diff diff, string? pathAndQuery)
    {
        if (!rule.Field.IsMatch(diff.Field))
        {
            return false;
        }

        if (rule.Path is not null)
        {
            if (pathAndQuery is null)
            {
                return false;
            }

            var subject = rule.Rule.Path!.Contains('?', StringComparison.Ordinal) ? pathAndQuery : pathAndQuery.Split('?')[0];
            if (!rule.Path.IsMatch(subject))
            {
                return false;
            }
        }

        return Value(rule.Legacy, diff.Legacy) && Value(rule.Migrated, diff.Migrated);
    }

    private static bool Value(Regex? pattern, string? value) => pattern is null || (value is not null && pattern.IsMatch(value));

    private static Regex Glob(string pattern, bool ignoreCase) => new(
        "^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal) + "$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None),
        TimeSpan.FromSeconds(2));

    private sealed class AcceptFile
    {
        [JsonPropertyName("accept")]
        public List<AcceptRule>? Accept { get; set; }
    }
}
