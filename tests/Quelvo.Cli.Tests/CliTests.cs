using System.Text.Json;

namespace Quelvo.Cli.Tests;

public class CliTests
{
    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public void Scan_prints_inventory_and_blocker_tables()
    {
        var (exitCode, output, _) = Run("scan", RepoPaths.Fixture("LegacyShop"));

        exitCode.ShouldBe(0);
        output.ShouldContain("PROJECTS");
        output.ShouldContain("old-style");
        output.ShouldContain("Largest ctrl");
        output.ShouldContain("SDK-style");
        output.ShouldContain("v4.7.2");
        output.ShouldContain("BLOCKERS");
        output.ShouldContain("HIGH");
        output.ShouldContain("No modern version; use built-in DI");
    }

    [Fact]
    public void Scan_json_is_valid_and_carries_the_same_data()
    {
        var (exitCode, output, _) = Run("scan", RepoPaths.Fixture("LegacyShop"), "--json");

        exitCode.ShouldBe(0);
        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("inventory").GetProperty("projects").GetArrayLength().ShouldBe(2);
        var first = json.RootElement.GetProperty("findings")[0];
        first.GetProperty("severity").GetString().ShouldBe("High");
        first.GetProperty("ruleId").GetString().ShouldBe("QV1002");
    }

    [Fact]
    public void Scan_fails_cleanly_on_a_missing_path()
    {
        var (exitCode, _, error) = Run("scan", Path.Combine(RepoPaths.Root, "does-not-exist"));

        exitCode.ShouldBe(1);
        error.ShouldContain("Path not found");
    }

    [Fact]
    public void Eval_fails_cleanly_on_a_missing_manifest()
    {
        var (exitCode, _, error) = Run("eval", Path.Combine(RepoPaths.Root, "does-not-exist.json"), "--corpus", RepoPaths.Root);

        exitCode.ShouldBe(1);
        error.ShouldContain("Manifest not found");
    }

    [Fact]
    public void Eval_needs_a_corpus_clone()
    {
        var (exitCode, _, _) = Run("eval", Path.Combine(RepoPaths.Manifests, "corpus.json"));

        exitCode.ShouldNotBe(0);
    }
}
