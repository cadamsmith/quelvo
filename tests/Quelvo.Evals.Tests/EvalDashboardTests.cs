using System.Diagnostics;
using System.Text.Json;
using Quelvo.Core;

namespace Quelvo.Evals.Tests;

/// <summary>The eval dashboard (ADR 0168): its history read from git, and the page it renders.</summary>
public sealed class EvalDashboardTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-dashboard-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git's object files are read-only
        }

        Directory.Delete(_root, recursive: true);
    }

    private static EvalScore Score(string name, bool built, params string[] codes) => new(name, built,
        new RunResult(name, built, false, false, 0m, 3) { BuildErrors = [.. codes.Select((c, i) => new BuildError(c, "App.csproj", $"F{i}.cs", 1, $"{c} message {i}"))] });

    private static EvalRunSummary Summary(params EvalScore[] scores) => new(scores.Length, scores.Count(s => s.MetExpectations), 0m, scores);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private void Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, process.StandardError.ReadToEnd());
    }

    private void Commit(string content, string subject)
    {
        Directory.CreateDirectory(Path.Combine(_root, "evals"));
        File.WriteAllText(Path.Combine(_root, "evals", "results.json"), content);
        Git("add", "-A");
        Git("commit", "-q", "-m", subject);
    }

    [Fact]
    public async Task Reads_every_committed_version_oldest_first_and_skips_one_that_does_not_parse()
    {
        Git("init", "-q");
        Commit(JsonSerializer.Serialize(Summary(Score("app", false, "CS0246", "CS0246")), Json), "First baseline (ADR 0001)");
        Commit("{ not json", "A broken version");
        Commit(JsonSerializer.Serialize(Summary(Score("app", true)), Json), "App builds (ADRs 0002, 0003)");
        var working = new EvalSnapshot(null, DateTimeOffset.UnixEpoch, "Not committed", Summary(Score("app", true)));

        var history = await EvalHistory.ReadAsync(_root, "evals/results.json", working, TestContext.Current.CancellationToken);

        history.Snapshots.Select(s => s.Subject).ShouldBe(["First baseline (ADR 0001)", "App builds (ADRs 0002, 0003)", "Not committed"]);
        history.Snapshots[0].Summary.Scores.Single().Result.BuildErrors.Count.ShouldBe(2);
        history.Snapshots[^1].Commit.ShouldBeNull();
        history.Skipped.ShouldHaveSingleItem().Length.ShouldBe(7);
        (await EvalHistory.RootAsync(Path.Combine(_root, "evals"), TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    [Fact]
    public void Renders_one_self_contained_page_with_the_data_inline()
    {
        var snapshots = new[]
        {
            new EvalSnapshot("aaaaaaaaaa", DateTimeOffset.Parse("2026-12-07T10:00:00Z"), "First (ADR 0082)",
                Summary(Score("eshop", false, "NU1101"), Score("synthetic-shop", false, "CS0246"))),
            new EvalSnapshot("bbbbbbbbbb", DateTimeOffset.Parse("2026-12-08T10:00:00Z"), "Second (ADRs 0083 and 0084)",
                Summary(Score("eshop", false, "CS0246", "CS0234"), Score("synthetic-shop", true))),
        };
        var manifest = new CorpusManifest(null,
        [
            new CorpusEntry("eshop", "quelvo-corpus", "0", ["mvc5"], new ExpectedOutcome(true, false, true)),
            new CorpusEntry("synthetic-shop", "quelvo-corpus", "0", ["mvc5"], new ExpectedOutcome(true, false, false)),
        ]);

        var html = EvalDashboard.Render(snapshots, manifest, DateTimeOffset.Parse("2026-12-10T00:00:00Z"));

        html.ShouldStartWith("<!DOCTYPE html>");
        html.ShouldNotContain("/*DATA*/");
        // Nothing is fetched: the only URL is the SVG namespace, an identifier.
        System.Text.RegularExpressions.Regex.Matches(html, @"https?://[^""\s)]+").Select(m => m.Value).Distinct().ShouldBe(["http://www.w3.org/2000/svg"]);
        html.ShouldNotContain("<script src", Case.Insensitive);
        html.ShouldNotContain("<link", Case.Insensitive);

        var data = Data(html);
        data.GetProperty("versions").GetArrayLength().ShouldBe(2);
        data.GetProperty("versions")[1].GetProperty("adrs").EnumerateArray().Select(a => a.GetString()).ShouldBe(["0083", "0084"]);
        data.GetProperty("entries").EnumerateArray().Select(e => (e.GetProperty("name").GetString(), e.GetProperty("kind").GetString()))
            .ShouldBe([("eshop", "real"), ("synthetic-shop", "synthetic")]);
        var eshop = data.GetProperty("cells").GetProperty("eshop");
        eshop[0].GetProperty("s").GetInt32().ShouldBe((int)RunStage.Restore);
        eshop[1].GetProperty("s").GetInt32().ShouldBe((int)RunStage.Compile);
        eshop[1].GetProperty("e").GetInt32().ShouldBe(2);
        data.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()).ShouldBe(["CS0234", "CS0246"]);
    }

    [Fact]
    public void Text_from_the_results_cannot_close_the_data_script()
    {
        var snapshots = new[] { new EvalSnapshot(null, DateTimeOffset.UnixEpoch, "</script><script>alert(1)</script>", Summary(Score("app", true))) };

        var html = EvalDashboard.Render(snapshots, null, DateTimeOffset.UnixEpoch);

        html.ShouldNotContain("<script>alert(1)");
        Data(html).GetProperty("versions")[0].GetProperty("subject").GetString().ShouldBe("</script><script>alert(1)</script>");
        Data(html).GetProperty("versions")[0].GetProperty("working").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public void Renders_an_empty_history()
    {
        Data(EvalDashboard.Render([], null, DateTimeOffset.UnixEpoch)).GetProperty("versions").GetArrayLength().ShouldBe(0);
    }

    private static JsonElement Data(string html)
    {
        const string open = "<script type=\"application/json\" id=\"data\">";
        var start = html.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        return JsonDocument.Parse(html[start..end]).RootElement;
    }
}
