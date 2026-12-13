using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quelvo.Agent;
using Quelvo.Analysis;
using Quelvo.Codemods;
using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Cli;

/// <summary>What one <c>quelvo migrate</c> run did, as <c>--json</c> writes it.</summary>
public sealed record MigrateResult(
    string Root,
    bool DryRun,
    IReadOnlyList<StepResult> Steps,
    IReadOnlyList<FileChange> Files,
    IReadOnlyList<CodemodNote> Notes,
    IReadOnlyList<CheckFailure> Failures,
    IReadOnlyList<string> SkippedFolders,
    IReadOnlyList<string> Latin1Files,
    MigrateBuild? Build = null);

/// <summary>
/// What <c>--build</c> did (ADR 0149): the build → fix loop's result (ADR 0146), then the tests of a clean build (ADR 0147).
/// <see cref="Tests"/> is null when no test ran; <see cref="TestProjects"/> says whether any could have.
/// </summary>
public sealed record MigrateBuild(
    bool Built,
    int Builds,
    string StopReason,
    IReadOnlyList<BuildFix> Fixes,
    IReadOnlyList<BuildError> Errors,
    string? Failure,
    int TestProjects,
    TestCounts? Tests,
    string? TestFailure)
{
    /// <summary>Packages restored only as a .NET Framework build (NU1701), as <c>Id Version (project)</c> (ADR 0185).</summary>
    public IReadOnlyList<string> FrameworkPackages { get; init; } = [];

    /// <summary>At least one test ran and none failed, or the app has no test projects at all.</summary>
    public bool TestsOk => TestFailure is null && (Tests is { Executed: > 0, Failed: 0 } || (Tests is null && TestProjects == 0));
}

/// <summary>
/// <c>quelvo migrate</c> (ADR 0048): runs every codemod over a folder, in pipeline order, and writes the result in
/// place. With <c>--build</c> (ADR 0149) it then builds the folder through the build → fix loop's deterministic fixers and
/// runs the tests of a clean build. Replay and the LLM step are not part of it yet, so the output still needs a person.
/// </summary>
public static class MigrateCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static Command Build(TextWriter output, TextWriter error)
    {
        var path = new Argument<string>("path") { Description = "Folder containing the legacy solution or projects. Changed in place." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show what would change; write nothing." };
        var json = new Option<bool>("--json") { Description = "Write the result as JSON instead of text." };
        var packages = new Option<string[]>("--package")
        {
            Description = "Id=Version of an internal package already ported and published at that version; references to it move there (ADR 0102). Repeatable.",
        };

        var build = new Option<bool>("--build")
        {
            Description = "After the codemods, build with dotnet, fix the restore errors a deterministic fixer can, and run the tests (ADR 0149).",
        };

        var command = new Command("migrate", "Migrate a solution in place with every codemod; --build then builds it, fixes what it can and runs its tests.");
        command.Arguments.Add(path);
        command.Options.Add(dryRun);
        command.Options.Add(json);
        command.Options.Add(packages);
        command.Options.Add(build);
        command.SetAction((parseResult, cancellationToken) => RunAsync(
            parseResult.GetValue(path)!, parseResult.GetValue(dryRun), parseResult.GetValue(json), output, error, parseResult.GetValue(packages) ?? [],
            parseResult.GetValue(build), cancellationToken: cancellationToken));
        return command;
    }

    /// <summary>
    /// Exit code 0 when every codemod ran cleanly and every change was written, and with <paramref name="build"/> when the
    /// folder also built and its tests passed (or it has no test projects); 1 otherwise. The changes are written either way.
    /// </summary>
    public static async Task<int> RunAsync(string target, bool dryRun, bool json, TextWriter output, TextWriter error,
        IReadOnlyList<string>? packages = null, bool build = false, IAppBuilder? builder = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(target))
        {
            error.WriteLine($"Path not found: {target}");
            return 1;
        }

        if (build && dryRun)
        {
            error.WriteLine("--build builds what the codemods wrote, so it cannot be combined with --dry-run.");
            return 1;
        }

        var ported = new List<(string Id, string Version)>();
        foreach (var package in packages ?? [])
        {
            var parts = package.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
            {
                error.WriteLine($"--package needs Id=Version: {package}");
                return 1;
            }

            ported.Add((parts[0], parts[1]));
        }

        var tree = SourceTree.Load(target);
        var run = CodemodPipeline.Run(tree.Texts, CodemodPipeline.WithPackages(ported));
        var files = dryRun ? tree.Diff(run.Tree) : tree.Write(run.Tree, run.Moves);
        var built = build ? await BuildAsync(tree.Root, builder ?? new DotnetBuilder(), cancellationToken).ConfigureAwait(false) : null;
        var result = new MigrateResult(
            tree.Root, dryRun, run.Steps, files, run.Notes, run.Failures, tree.Skipped, [.. tree.Latin1Paths], built);

        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else
        {
            WriteText(result, output);
        }

        return result.Failures.Count == 0 && result.Files.All(f => f.Error is null) && (built is null || (built.Built && built.TestsOk)) ? 0 : 1;
    }

    /// <summary>The build → fix loop on the folder, then its tests when it built. Test results go to a temp folder, not the app's.</summary>
    private static async Task<MigrateBuild> BuildAsync(string root, IAppBuilder builder, CancellationToken cancellationToken)
    {
        var loop = await new BuildFixLoop(BuildFixers.Default).RunAsync(root, async ct =>
        {
            var outcome = await builder.BuildAsync(root, null, ct).ConfigureAwait(false);
            return new BuildAttempt(outcome.Succeeded, outcome.Errors, outcome.Failure) { FrameworkPackages = outcome.FrameworkPackages };
        }, cancellationToken).ConfigureAwait(false);

        TestOutcome? tested = null;
        if (loop.Last.Succeeded)
        {
            var results = Path.Combine(Path.GetTempPath(), $"quelvo-test-results-{Guid.NewGuid():N}");
            try
            {
                tested = await builder.TestAsync(root, results, null, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (Directory.Exists(results))
                {
                    Directory.Delete(results, recursive: true);
                }
            }
        }

        var testProjects = BuildFixLoop.LoadProjects(root).Values.Count(TestProjects.IsTestProject);
        return new MigrateBuild(loop.Last.Succeeded, loop.Builds, loop.StopReason, loop.Fixes, loop.Last.Errors, loop.Last.Failure,
            testProjects, tested?.Counts, tested?.Failure) { FrameworkPackages = loop.Last.FrameworkPackages };
    }

    private const int ExamplesPerCode = 3;

    private static void WriteBuild(MigrateBuild build, TextWriter output)
    {
        output.WriteLine();
        output.WriteLine("BUILD");
        output.WriteLine(build.Built
            ? $"  Built after {build.Builds} build(s)."
            : $"  Not built after {build.Builds} build(s): {build.StopReason}{(build.Failure is null ? "" : $" ({build.Failure})")}.");
        if (build.Fixes.Count > 0)
        {
            output.WriteLine($"  Fixed: {build.Fixes.Count}");
            foreach (var fix in build.Fixes)
            {
                output.WriteLine($"    [{fix.Fixer}] {fix.Path}: {fix.Summary}");
            }
        }

        if (build.Errors.Count > 0)
        {
            output.WriteLine($"  Errors left: {build.Errors.Count} distinct (all of them with --json)");
            foreach (var code in build.Errors.GroupBy(e => e.Code, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                output.WriteLine($"    {code.Key} x{code.Count()}");
                foreach (var each in code.Take(ExamplesPerCode))
                {
                    var where = each.File ?? each.Project ?? "";
                    var message = each.Message.Length > 160 ? each.Message[..157] + "..." : each.Message;
                    output.WriteLine($"      {where}{(each.Line is { } line ? $"({line})" : "")}: {message}");
                }
            }
        }

        if (build.FrameworkPackages.Count > 0)
        {
            output.WriteLine($"  .NET Framework-only packages: {build.FrameworkPackages.Count}. Restore could only take their .NET Framework "
                             + "build (NU1701): the app may compile and still fail when it runs. Upgrade or replace each (ADR 0185).");
            foreach (var package in build.FrameworkPackages)
            {
                output.WriteLine($"    {package}");
            }
        }

        output.WriteLine($"  Tests: {DescribeTests(build)}");
    }

    private static string DescribeTests(MigrateBuild build) => build switch
    {
        { Built: false } => "not run: the build failed",
        { TestFailure: { } failure } => failure,
        { Tests: { Executed: 0 } t } => $"none of {t.Total} ran",
        { Tests: { Failed: > 0 } t } => $"{t.Failed} of {t.Executed} failed: {string.Join(", ", t.FailedTests.Take(10))}{(t.FailedTests.Count > 10 ? ", ..." : "")}",
        { Tests: { } t } => $"{t.Passed} of {t.Executed} passed{(t.Total > t.Executed ? $", {t.Total - t.Executed} skipped" : "")}",
        { TestProjects: > 0 } => $"{build.TestProjects} test project(s), but dotnet test ran no tests (no test SDK or adapter it can run)",
        _ => "none: no test projects",
    };

    private static void WriteText(MigrateResult result, TextWriter output)
    {
        output.WriteLine($"{(result.DryRun ? "Dry run (nothing written)" : "Migrated in place")}: {result.Root}");
        output.WriteLine(result.Build is null
            ? "Codemods only: add --build to build, fix what it can and run the tests. Replay is still by hand."
            : "Codemods, then build → fix and the tests. Replay is still by hand.");
        output.WriteLine($"Files: {Count(result.Files, FileChangeKind.Added)} added, {Count(result.Files, FileChangeKind.Modified)} modified, "
            + $"{Count(result.Files, FileChangeKind.Deleted)} deleted   Notes: {result.Notes.Count}   Failures: {result.Failures.Count}");

        output.WriteLine();
        output.WriteLine("CODEMODS");
        var width = result.Steps.Max(s => s.Codemod.Length);
        output.WriteLine($"  {"Codemod".PadRight(width)}  Applicable  Changed  Notes");
        foreach (var step in result.Steps)
        {
            output.WriteLine($"  {step.Codemod.PadRight(width)}  {step.Applicable,10}  {step.Changed,7}  {step.Notes,5}");
        }

        if (result.Files.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("FILES");
            foreach (var file in result.Files)
            {
                var mark = file.Kind switch
                {
                    FileChangeKind.Added => "A",
                    FileChangeKind.Deleted => "D",
                    _ => "M",
                };
                output.WriteLine(file.Error is null ? $"  {mark} {file.Path}" : $"  {mark} {file.Path}   NOT WRITTEN: {file.Error}");
            }
        }

        if (result.Notes.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("NOTES");
            foreach (var project in result.Notes.GroupBy(n => n.Project, StringComparer.Ordinal))
            {
                output.WriteLine($"  {project.Key}");
                foreach (var note in project)
                {
                    output.WriteLine($"    [{note.Codemod}] {note.Text}");
                }
            }
        }

        if (result.Failures.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("FAILURES");
            foreach (var failure in result.Failures)
            {
                output.WriteLine($"  [{failure.Codemod}] {failure.Kind} {failure.Path}: {failure.Detail}");
            }
        }

        if (result.SkippedFolders.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("SKIPPED (restored packages)");
            foreach (var folder in result.SkippedFolders)
            {
                output.WriteLine($"  {folder}");
            }
        }

        if (result.Latin1Files.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("NOT UTF-8 (read and written as Latin-1)");
            foreach (var file in result.Latin1Files)
            {
                output.WriteLine($"  {file}");
            }
        }

        if (result.Build is not null)
        {
            WriteBuild(result.Build, output);
        }
    }

    private static int Count(IReadOnlyList<FileChange> files, FileChangeKind kind) => files.Count(f => f.Kind == kind);
}
