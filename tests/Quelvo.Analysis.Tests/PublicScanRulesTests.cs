using System.Text.Json;
using System.Text.Json.Nodes;
using Quelvo.Core;

namespace Quelvo.Analysis.Tests;

/// <summary>
/// Keeps <c>docs/blocker-scan/</c> in step with the analyzers (ADR 0056). The site copies those files and runs the same
/// cases against its own matcher. To regenerate after changing a rule, run these tests with
/// <c>QUELVO_UPDATE_BLOCKER_SCAN=1</c>, review the diff, and copy the files to quelvo-site.
/// </summary>
public class PublicScanRulesTests
{
    private const string UpdateVariable = "QUELVO_UPDATE_BLOCKER_SCAN";

    private static readonly string Folder = Path.Combine(RepoPaths.Root, "docs", "blocker-scan");

    private static bool Updating => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    public static TheoryData<string> Cases() =>
        [.. Directory.GetDirectories(Path.Combine(Folder, "cases")).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal)];

    [Fact]
    public void Rules_file_matches_the_analyzers()
    {
        var path = Path.Combine(Folder, "rules.json");
        var expected = PublicScanRules.ToJson();
        if (Updating)
        {
            File.WriteAllText(path, expected);
        }

        File.ReadAllText(path).ReplaceLineEndings("\n")
            .ShouldBe(expected, $"docs/blocker-scan/rules.json is stale. Run the tests with {UpdateVariable}=1 and copy it to quelvo-site.");
    }

    [Fact]
    public void Publishes_every_package_rule_and_the_single_file_web_config_rules_without_recipe_pointers()
    {
        var json = JsonNode.Parse(PublicScanRules.ToJson())!;

        json["packageRules"]!.AsArray().Select(r => (string)r!["ruleId"]!)
            .ShouldBe(PackageAnalyzer.DefaultRules.Select(r => r.RuleId));
        json["webConfigRules"]!.AsArray().Select(r => (string)r!["ruleId"]!)
            .ShouldBe(["QV4001", "QV4003", "QV4004", "QV4005"]);
        PublicScanRules.ToJson().ShouldNotContain("recipes/");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Case_findings_match_the_expected_file(string name)
    {
        var caseFolder = Path.Combine(Folder, "cases", name);
        var path = Path.Combine(caseFolder, "expected.json");
        var actual = Scan(caseFolder);
        if (Updating)
        {
            File.WriteAllText(path, actual);
        }

        File.ReadAllText(path).ReplaceLineEndings("\n")
            .ShouldBe(actual, $"{name}/expected.json is stale. Run the tests with {UpdateVariable}=1 and copy it to quelvo-site.");
    }

    [Fact]
    public void Web_config_rule_messages_keep_their_recipe_pointer_in_the_cli()
    {
        WebConfigAnalyzer.HttpModules.Format(2, "A, B").ShouldBe(
            "2 module(s): A, B. Each needs a middleware equivalent at the right place in the pipeline. "
            + "See recipes/httpmodules-to-middleware.md.");
        WebConfigAnalyzer.MachineKey.Format().ShouldNotContain("See ");
    }

    /// <summary>
    /// Runs the real analyzers on one case as a single project, keeps the published rules, and writes the findings
    /// the way the site shows them: no recipe pointer, a package finding's location is "Id Version", a web.config
    /// finding has none.
    /// </summary>
    private static string Scan(string caseFolder)
    {
        var root = Directory.CreateTempSubdirectory("quelvo-blocker-scan-");
        try
        {
            var app = Directory.CreateDirectory(Path.Combine(root.FullName, "App"));
            foreach (var file in new[] { "packages.config", "web.config" })
            {
                var source = Path.Combine(caseFolder, file);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(app.FullName, file));
                }
            }

            var context = new AnalysisContext(root.FullName);
            context.Projects.Add(new ProjectInfo("App", "App/App.csproj", "C#", ProjectFormat.OldStyle, [], []));
            foreach (var analyzer in new IAnalyzer[] { new PackageAnalyzer(), new WebConfigAnalyzer(), new BlockerRanker() })
            {
                analyzer.Analyze(context);
            }

            var recipes = WebConfigAnalyzer.SingleFileRules
                .Where(r => r.Recipe is not null)
                .ToDictionary(r => r.RuleId, r => $" See {r.Recipe}.");
            var findings = new JsonArray([.. context.Findings
                .Where(f => PublicScanRules.RuleIds.Contains(f.RuleId))
                .Select(f => (JsonNode)new JsonObject
                {
                    ["ruleId"] = f.RuleId,
                    ["severity"] = f.Severity.ToString(),
                    ["title"] = f.Title,
                    ["message"] = recipes.TryGetValue(f.RuleId, out var pointer) && f.Message.EndsWith(pointer, StringComparison.Ordinal)
                        ? f.Message[..^pointer.Length]
                        : f.Message,
                    ["location"] = f.RuleId.StartsWith("QV1", StringComparison.Ordinal) ? f.Location : null,
                    ["count"] = f.Count,
                })]);

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            return new JsonObject { ["findings"] = findings }.ToJsonString(options).ReplaceLineEndings("\n") + "\n";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
