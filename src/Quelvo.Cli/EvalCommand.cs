using System.CommandLine;
using System.Text.Json;
using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo eval</c> (ADR 0074): runs the corpus entries in a manifest and scores each against its expected outcome.
/// The runner is codemods then build: no agent, no LLM, no tests or replay yet.
/// </summary>
public static class EvalCommand
{
    public static Command Build(TextWriter output, TextWriter error, Func<string, IEvalRunner>? runnerFactory = null)
    {
        var manifest = new Argument<string>("manifest") { Description = "Manifest JSON listing corpus entries (see evals/manifests)." };
        var corpus = new Option<string>("--corpus") { Description = "Local clone of quelvo-corpus that has the pinned commits.", Required = true };
        var entry = new Option<string?>("--entry") { Description = "Run only the entry with this name." };
        var results = new Option<string?>("--results") { Description = "Write the scored results as JSON to this file." };
        var keep = new Option<bool>("--keep") { Description = "Keep each entry's migrated folder in the temp folder, for inspection." };
        var baseline = new Option<string?>("--baseline")
        {
            Description = "Compare with an earlier results file (e.g. evals/baselines/corpus.json). The exit code is then 1 only for a regression.",
        };

        var command = new Command("eval", "Run corpus entries through codemods and a build, and score them. No agent, tests or replay yet.");
        command.Arguments.Add(manifest);
        command.Options.Add(corpus);
        command.Options.Add(entry);
        command.Options.Add(results);
        command.Options.Add(keep);
        command.Options.Add(baseline);
        command.SetAction((parseResult, cancellationToken) =>
        {
            var corpusPath = parseResult.GetValue(corpus)!;
            var keepWork = parseResult.GetValue(keep);
            var factory = runnerFactory ?? (clone => new CodemodBuildRunner(clone, new DotnetBuilder(nuGetAudit: false, frameworkPackagesAsErrors: false), keepWork: keepWork,
                hiddenCompiler: new RoslynHiddenErrorCompiler()));
            return RunAsync(
                parseResult.GetValue(manifest)!, corpusPath, parseResult.GetValue(entry), parseResult.GetValue(results),
                factory, output, error, cancellationToken, parseResult.GetValue(baseline), dashboardFrom: Directory.GetCurrentDirectory());
        });
        return command;
    }

    /// <summary>
    /// Exit code 0 when every entry met its expectations, 1 when one did not or the input was wrong. With a baseline,
    /// 1 only when an entry regressed against it (ADR 0082) or the input was wrong: every entry misses its target today.
    /// </summary>
    public static async Task<int> RunAsync(
        string manifestPath,
        string corpusPath,
        string? entryName,
        string? resultsPath,
        Func<string, IEvalRunner> runnerFactory,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        string? baselinePath = null,
        string? dashboardFrom = null)
    {
        if (!File.Exists(manifestPath))
        {
            error.WriteLine($"Manifest not found: {manifestPath}");
            return 1;
        }

        if (!Directory.Exists(corpusPath))
        {
            error.WriteLine($"Corpus clone not found: {corpusPath}");
            return 1;
        }

        EvalRunSummary? baseline = null;
        if (baselinePath is not null)
        {
            try
            {
                baseline = EvalRunSummary.Load(baselinePath);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                error.WriteLine($"Could not read baseline {baselinePath}: {ex.Message}");
                return 1;
            }
        }

        CorpusManifest loaded;
        try
        {
            loaded = CorpusManifest.Load(manifestPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            error.WriteLine($"Could not read manifest {manifestPath}: {ex.Message}");
            return 1;
        }

        if (entryName is not null)
        {
            var only = loaded.Entries.Where(e => e.Name == entryName).ToList();
            if (only.Count == 0)
            {
                error.WriteLine($"No entry named {entryName} in {manifestPath}. Entries: {string.Join(", ", loaded.Entries.Select(e => e.Name))}");
                return 1;
            }

            loaded = loaded with { Entries = only };
            if (baseline is not null)
            {
                baseline = baseline with { Scores = [.. baseline.Scores.Where(s => s.Name == entryName)] };
            }
        }

        var summary = await new EvalHarness(runnerFactory(Path.GetFullPath(corpusPath)))
            .RunAsync(loaded, resultsPath, cancellationToken).ConfigureAwait(false);

        output.WriteLine($"Eval: {summary.Passed} of {summary.Total} met expectations. Cost ${summary.TotalCostUsd:0.00}.");
        output.WriteLine("Codemods, build → fix and tests: replay is not run yet, so it never counts as passed.");
        output.WriteLine();
        var width = Math.Max(5, summary.Scores.Max(s => s.Name.Length));
        output.WriteLine($"  {"Entry".PadRight(width)}  Met  Built  Errors  Tests  Steps  Not run");
        foreach (var score in summary.Scores)
        {
            var result = score.Result;
            output.WriteLine($"  {score.Name.PadRight(width)}  {(score.MetExpectations ? "yes" : "no"),3}  {(result.Built ? "yes" : "no"),5}  "
                + $"{result.BuildErrors.Count,6}  {(result.Tests is { } t ? $"{t.Passed}/{t.Executed}" : "-"),5}  {result.Steps,5}  {string.Join(", ", result.NotRun)}");
            if (result.FailureReason is not null)
            {
                output.WriteLine($"  {new string(' ', width)}  {result.FailureReason}");
            }

            // ADR 0199: what the projects behind a failed one hold, compiled anyway.
            if (result.Hidden is { } hidden)
            {
                var inTests = hidden.Groups.Sum(g => g.InTests);
                output.WriteLine($"  {new string(' ', width)}  not shown by the build: {hidden.Total} more error(s) ({Codes(hidden.Groups)}), "
                    + $"{hidden.Total - hidden.ExtraErrors} in {hidden.Projects} project(s) behind failed ones and {hidden.ExtraErrors} in the failed projects' method bodies"
                    + (inTests > 0 ? $"; {inTests} in test projects" : "") + "; "
                    + $"the compiler matched {hidden.MatchedErrors} of the build's {hidden.CheckedErrors} C# error(s)"
                    + (hidden.NotLoaded.Count > 0 ? $"; {hidden.NotLoaded.Count} project(s) not compiled" : ""));
            }

            if (result.Hidden is { SystemWebReferences.Count: > 0 } through)
            {
                output.WriteLine($"  {new string(' ', width)}  CS7069 (needs System.Web) through: "
                    + string.Join(", ", through.SystemWebReferences.Take(5).Select(r => $"{r.Reference} x{r.Errors}"))
                    + (through.SystemWebReferences.Count > 5 ? ", ..." : ""));
            }

            if (result.Hidden is { UnreferencedAssemblyReferences.Count: > 0 } unreferenced)
            {
                output.WriteLine($"  {new string(' ', width)}  CS0012 (needs an assembly that isn't referenced) through: "
                    + string.Join(", ", unreferenced.UnreferencedAssemblyReferences.Take(5).Select(r => $"{r.Reference} x{r.Errors}"))
                    + (unreferenced.UnreferencedAssemblyReferences.Count > 5 ? ", ..." : ""));
            }

            // ADR 0185: compiles, but restored as a .NET Framework build, so it may fail when the app runs.
            if (result.FrameworkPackages.Count > 0)
            {
                var ids = result.FrameworkPackages.Select(p => p.Split(' ')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                output.WriteLine($"  {new string(' ', width)}  .NET Framework-only packages ({ids.Count}): {string.Join(", ", ids.Take(8))}{(ids.Count > 8 ? ", ..." : "")}");
            }
        }

        WriteGroups(summary, output);
        WriteBar(summary, loaded.Entries.Where(e => e.CommonShapes).Select(e => e.Name).ToHashSet(StringComparer.Ordinal), output);
        var regressed = baseline is not null && WriteComparison(EvalComparison.Compare(baseline, summary), baselinePath!, output);

        if (resultsPath is not null)
        {
            output.WriteLine();
            output.WriteLine($"Results: {resultsPath}");
        }

        // ADR 0168: a full run refreshes the dashboard, with this run on top of the committed history.
        if (dashboardFrom is not null && entryName is null)
        {
            await RefreshDashboardAsync(dashboardFrom, summary, output, error, cancellationToken).ConfigureAwait(false);
        }

        return baseline is not null ? (regressed ? 1 : 0) : summary.Passed == summary.Total ? 0 : 1;
    }

    /// <summary>
    /// Rewrites <c>evals/dashboard.html</c> when <paramref name="folder"/> is in a repository with the baseline. A failure
    /// is a warning: the eval's result and exit code don't depend on the page.
    /// </summary>
    private static async Task RefreshDashboardAsync(string folder, EvalRunSummary summary, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        try
        {
            if (await EvalHistory.RootAsync(folder, cancellationToken).ConfigureAwait(false) is not { } root
                || !File.Exists(Path.Combine(root, EvalDashboardCommand.DefaultBaseline)))
            {
                return;
            }

            var working = new EvalSnapshot(null, DateTimeOffset.Now, "Not committed: this quelvo eval run", summary);
            var written = await EvalDashboardCommand.WriteAsync(root, EvalDashboardCommand.DefaultBaseline, EvalDashboardCommand.DefaultManifest,
                EvalDashboardCommand.DefaultOutput, working, cancellationToken).ConfigureAwait(false);
            output.WriteLine($"Dashboard: {written.Path}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Dashboard not refreshed: {ex.Message}");
        }
    }

    private const int GroupsShown = 10;

    private static string Codes(IReadOnlyList<HiddenErrorGroup> groups) => groups.Count == 0 ? "none"
        : string.Join(", ", groups.GroupBy(g => g.Code).Select(g => (g.Key, Count: g.Sum(x => x.Count)))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.Ordinal).Take(4).Select(g => $"{g.Key} x{g.Count}"));

    /// <summary>The build errors several entries share, most entries first.</summary>
    private static void WriteGroups(EvalRunSummary summary, TextWriter output)
    {
        var groups = EvalComparison.Groups(summary).Where(g => g.Entries.Count > 1).ToList();
        if (groups.Count == 0)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine($"Failure groups (errors in more than one entry, top {Math.Min(GroupsShown, groups.Count)} of {groups.Count}):");
        foreach (var group in groups.Take(GroupsShown))
        {
            output.WriteLine($"  {group.Entries.Count,2} entries  {group.Code}  {group.Message}");
        }

        // ADR 0199: the same, counting the errors behind failed projects too.
        var deep = EvalComparison.Groups(summary, includeHidden: true).Where(g => g.Entries.Count > 1).ToList();
        if (summary.Scores.Any(s => s.Result.Hidden is { Groups.Count: > 0 }))
        {
            output.WriteLine();
            output.WriteLine($"With the errors behind failed projects (top {Math.Min(GroupsShown, deep.Count)} of {deep.Count}):");
            foreach (var group in deep.Take(GroupsShown))
            {
                output.WriteLine($"  {group.Entries.Count,2} entries  {group.Occurrences,5}x  {group.Code}  {group.Message}");
            }
        }
    }

    /// <summary>ADR 0201: the root causes the common-shapes entries share, which the line's codemods must cover.</summary>
    private static void WriteBar(EvalRunSummary summary, IReadOnlySet<string> entries, TextWriter output)
    {
        var present = summary.Scores.Count(s => entries.Contains(s.Name));
        if (present == 0)
        {
            return;
        }

        var causes = RootCauses.Find(summary, entries);
        var shared = causes.Where(c => c.Entries.Count >= RootCauses.Shared).ToList();
        output.WriteLine();
        output.WriteLine($"Common shapes bar (ADR 0201): {shared.Count} root cause(s) in {RootCauses.Shared}+ of the {present} common-shapes entries, "
            + $"{shared.Sum(c => c.Errors)} error(s) ({shared.Sum(c => c.InTests)} in test projects); {causes.Count} cause(s) in all.");
        foreach (var cause in shared.Take(GroupsShown * 2))
        {
            output.WriteLine($"  {cause.Entries.Count,2} entries  {cause.Errors,5}x  {cause.Cause}");
        }
    }

    /// <summary>Writes the comparison with the baseline; true when an entry regressed.</summary>
    private static bool WriteComparison(IReadOnlyList<EntryComparison> comparisons, string baselinePath, TextWriter output)
    {
        output.WriteLine();
        var regressions = comparisons.Count(c => c.Change is EntryChange.Regressed or EntryChange.Missing);
        output.WriteLine($"Against {baselinePath}: {regressions} regression(s), "
            + $"{comparisons.Count(c => c.Change == EntryChange.Better)} better, {comparisons.Count(c => c.Change == EntryChange.New)} new.");
        foreach (var comparison in comparisons.Where(c => c.Change != EntryChange.Same || c.NewErrors.Count + c.GoneErrors.Count > 0))
        {
            output.WriteLine($"  {comparison.Name}: {comparison.Change.ToString().ToLowerInvariant()}"
                + (comparison.Reasons.Count > 0 ? ": " + string.Join("; ", comparison.Reasons) : ""));
            foreach (var gone in comparison.GoneErrors)
            {
                output.WriteLine($"    - {gone}");
            }

            foreach (var added in comparison.NewErrors)
            {
                output.WriteLine($"    + {added}");
            }
        }

        return regressions > 0;
    }
}
