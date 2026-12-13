using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Quelvo.Analysis;

/// <summary>
/// The scan rules that are published for the site's in-browser blocker scan (ADR 0056): every package rule and the
/// web.config rules one pasted file can trigger. The site copies <c>docs/blocker-scan/rules.json</c>, which a test
/// keeps equal to <see cref="ToJson"/>. Recipe pointers stay out: the recipes are not public.
/// </summary>
public static class PublicScanRules
{
    public static string ToJson()
    {
        var document = new JsonObject
        {
            ["note"] = "Generated from src/Quelvo.Analysis in cadamsmith/quelvo (ADR 0056). Do not edit by hand.",
            ["packageRules"] = new JsonArray([.. PackageAnalyzer.DefaultRules.Select(r => (JsonNode)new JsonObject
            {
                ["ruleId"] = r.RuleId,
                ["packageIds"] = new JsonArray([.. r.PackageIds.Select(id => (JsonNode)JsonValue.Create(id))]),
                ["versionPrefix"] = r.VersionPrefix,
                ["severity"] = r.Severity.ToString(),
                ["title"] = r.Title,
                ["message"] = r.Message,
            })]),
            ["webConfigRules"] = new JsonArray([.. WebConfigAnalyzer.SingleFileRules.Select(r => (JsonNode)new JsonObject
            {
                ["ruleId"] = r.RuleId,
                ["trigger"] = r.Trigger,
                ["severity"] = r.Severity.ToString(),
                ["title"] = r.Title,
                ["message"] = r.Message,
            })]),
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        return document.ToJsonString(options).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>The ids of the published rules, for filtering a scan's findings to what the site can report.</summary>
    public static IReadOnlySet<string> RuleIds { get; } =
        PackageAnalyzer.DefaultRules.Select(r => r.RuleId)
            .Concat(WebConfigAnalyzer.SingleFileRules.Select(r => r.RuleId))
            .ToHashSet(StringComparer.Ordinal);
}
