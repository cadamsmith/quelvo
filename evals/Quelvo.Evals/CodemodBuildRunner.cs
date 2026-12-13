using System.Diagnostics;
using System.Formats.Tar;
using System.Text.RegularExpressions;
using Quelvo.Agent;
using Quelvo.Analysis;
using Quelvo.Codemods;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>
/// The first real <see cref="IEvalRunner"/> (ADR 0074): no LLM. For one corpus entry it takes the app folder at the pinned
/// commit out of a local quelvo-corpus clone, runs every codemod as <c>quelvo migrate</c> does, and builds the result
/// through the build → fix loop with the deterministic fixers (<see cref="BuildFixLoop"/>, ADR 0146). A clean build is
/// tested with <c>dotnet test</c> (ADR 0147). Tests and replay are not run: they are listed in <see cref="RunResult.NotRun"/> and their
/// flags stay false, so an entry that expects them fails until the agent loop runs them.
/// </summary>
/// <remarks>
/// <c>sharedPackages</c> is the NuGet packages folder a ported package's consumers fall back on (ADR 0102): the user's own
/// unless given.
/// </remarks>
public sealed partial class CodemodBuildRunner(string corpusClone, IAppBuilder builder, string? workRoot = null, bool keepWork = false,
    string? sharedPackages = null, IReadOnlyList<IBuildFixer>? fixers = null, IHiddenErrorCompiler? hiddenCompiler = null) : IEvalRunner
{
    public static IReadOnlyList<string> ChecksNotRun { get; } = ["tests", "replay"];

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex FullSha();

    public async Task<RunResult> RunAsync(CorpusEntry entry, CancellationToken cancellationToken = default)
    {
        if (!FullSha().IsMatch(entry.Commit))
        {
            return Failed(entry, $"commit is not a full 40-character SHA: {entry.Commit}");
        }

        if (entry.Commit.All(c => c == '0'))
        {
            return Failed(entry, "commit is the all-zero placeholder from corpus.example.json");
        }

        // Outside this repo, so our Directory.Build.props, Directory.Packages.props and global.json do not reach the build.
        var work = Path.Combine(workRoot ?? Path.GetTempPath(), $"quelvo-eval-{entry.Name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var appFolder = await CheckOutAsync(entry, work, cancellationToken).ConfigureAwait(false);

            // Ported packages (ADR 0102): migrated and packed into the work copy of their feed, restored through a packages
            // folder of this run's own so a package from an earlier run is never reused.
            var ported = entry.Ported ?? [];
            var shared = sharedPackages ?? SharedPackagesFolder();
            var environment = ported.Count == 0 ? null : PackagesEnvironment(work, shared);
            foreach (var package in ported)
            {
                // NuGet takes a package version from a fallback folder before any feed: one there would be built against instead of this pack.
                var stale = Path.Combine(shared, package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant());
                if (Directory.Exists(stale))
                {
                    return Failed(entry, $"ported package {package.Id} {package.Version} is already in the shared NuGet packages folder, where a "
                                         + $"restore would take it instead of this run's pack: delete {stale}");
                }

                var source = Path.Combine([work, .. package.Path.Trim('/').Split('/')]);
                var sourceTree = SourceTree.Load(source);
                var sourceRun = CodemodPipeline.Run(sourceTree.Texts, CodemodPipeline.Default);
                sourceTree.Write(sourceRun.Tree, sourceRun.Moves);
                var pack = await builder.PackAsync(Path.Combine([source, .. package.Project.Split('/')]), package.Version,
                    Path.Combine([work, .. package.Feed.Trim('/').Split('/')]), environment, cancellationToken).ConfigureAwait(false);
                if (!pack.Succeeded)
                {
                    var reason = pack.Errors.Count > 0 ? $"{pack.Errors.Count} distinct error(s) ({Codes(pack.Errors)})" : pack.Failure;
                    return Failed(entry, $"ported package {package.Id} {package.Version} did not pack: {reason}") with { BuildErrors = [.. pack.Errors.Select(e => BuildOutputParser.Relocate(e, appFolder, work))] };
                }
            }

            // A solution's projects outside the entry's folder (in a support path) are migrated too (ADR 0207).
            var migrationRoot = MigrationRoot(appFolder, work);
            var tree = SourceTree.Load(migrationRoot);
            var codemods = CodemodPipeline.Run(tree.Texts, CodemodPipeline.WithPackages([.. ported.Select(p => (p.Id, p.Version))]));
            var written = tree.Write(codemods.Tree, codemods.Moves);

            var targets = 0;
            var loop = await new BuildFixLoop(fixers ?? BuildFixers.Default) { ProjectsRoot = migrationRoot }.RunAsync(appFolder, async ct =>
            {
                var outcome = await builder.BuildAsync(appFolder, environment, ct).ConfigureAwait(false);
                targets = outcome.Targets.Count;
                return new BuildAttempt(outcome.Succeeded, [.. outcome.Errors.Select(e => AboveApp(e, appFolder, migrationRoot))], outcome.Failure)
                {
                    FrameworkPackages = outcome.FrameworkPackages,
                };
            }, cancellationToken).ConfigureAwait(false);
            var build = loop.Last;

            // The projects behind a failed one, compiled anyway, to measure what is left (ADR 0199).
            var hidden = !build.Succeeded && hiddenCompiler is not null && build.Errors.Count > 0
                ? await MeasureHiddenAsync(hiddenCompiler, appFolder, build.Errors, cancellationToken).ConfigureAwait(false)
                : null;

            // Tests only after a clean build. No TRX file means no test ran, whatever dotnet test's exit code says (ADR 0147).
            TestOutcome? tested = build.Succeeded
                ? await builder.TestAsync(appFolder, Path.Combine(work, "test-results"), environment, cancellationToken).ConfigureAwait(false)
                : null;
            var tests = tested?.Counts;

            var problems = new List<string>();
            if (codemods.Failures.Count > 0)
            {
                problems.Add($"{codemods.Failures.Count} codemod failure(s): "
                    + string.Join(", ", codemods.Failures.Select(f => $"{f.Codemod} {f.Kind} {f.Path}")));
            }

            var unwritten = written.Where(f => f.Error is not null).ToList();
            if (unwritten.Count > 0)
            {
                problems.Add($"{unwritten.Count} file(s) not written: " + string.Join(", ", unwritten.Select(f => f.Path)));
            }

            if (!build.Succeeded)
            {
                problems.Add(build.Errors.Count > 0
                    ? $"build failed: {build.Errors.Count} distinct error(s) ({Codes(build.Errors)})"
                    : $"build failed: {build.Failure}");
            }

            if (tested is not null)
            {
                var testProjects = BuildFixLoop.LoadProjects(appFolder).Values.Count(TestProjects.IsTestProject);
                if (tested.Failure is not null)
                {
                    problems.Add($"tests: {tested.Failure}");
                }
                else if (tests is null && testProjects > 0)
                {
                    problems.Add($"tests: {testProjects} test project(s), but dotnet test ran no tests (no test SDK or adapter it can run)");
                }
                else if (tests is { Failed: > 0 })
                {
                    problems.Add($"tests: {tests.Failed} of {tests.Executed} failed ({string.Join(", ", tests.FailedTests.Take(5))}"
                        + (tests.FailedTests.Count > 5 ? ", ..." : string.Empty) + ")");
                }
                else if (tests is { Executed: 0 })
                {
                    problems.Add($"tests: none of {tests.Total} ran");
                }
            }

            // One step per codemod that changed something, one per solution built on each build, one per fix, and one per
            // solution tested when tests ran.
            var steps = codemods.Steps.Count(s => s.Changed > 0) + (targets * loop.Builds) + loop.Fixes.Count
                + (tests is null ? 0 : tested!.Targets.Count);
            return new RunResult(
                entry.Name,
                Built: build.Succeeded,
                TestsPassed: tests is { Executed: > 0, Failed: 0 } && tested!.Failure is null,
                ReplayClean: false,
                CostUsd: 0m,
                Steps: steps,
                FailureReason: problems.Count == 0 ? null : string.Join("; ", problems))
            {
                NotRun = tests is null ? ChecksNotRun : ["replay"],
                Tests = tests,
                BuildErrors = [.. build.Errors.Select(e => BuildOutputParser.Relocate(e, appFolder, work))],
                Hidden = hidden,
                BuildFixes = [.. loop.Fixes.Select(f => $"{f.Fixer} {f.Path}: {f.Summary}")],
                FrameworkPackages = build.FrameworkPackages,
                CodemodFailures = codemods.Failures.Count,
                UnwrittenFiles = unwritten.Count,
            };
        }
        catch (EvalSetupException ex)
        {
            return Failed(entry, ex.Message);
        }
        finally
        {
            if (!keepWork)
            {
                TryDelete(work);
            }
        }
    }

    /// <summary>The measurement never decides the outcome (ADR 0199): if it throws, the run goes on with the failure noted.</summary>
    /// <summary>
    /// The folder the codemods run over: the entry's folder, or the nearest folder above it that also holds every project
    /// its solutions reference, as long as that is inside the work copy (ADR 0207). A customer migrates the repository
    /// that holds the solution, so the projects it builds are converted wherever they sit.
    /// </summary>
    public static string MigrationRoot(string appFolder, string work)
    {
        var app = Path.GetFullPath(appFolder);
        var limit = Path.GetFullPath(work);
        var root = app;
        foreach (var solution in DotnetBuilder.Solutions(app))
        {
            foreach (var project in SolutionProjects(File.ReadAllText(Path.Combine(app, solution))))
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(app, project)))!;
                if (IsUnder(folder, limit))
                {
                    root = CommonFolder(root, folder);
                }
            }
        }

        return IsUnder(root, limit) ? root : app;
    }

    /// <summary>
    /// An error in a project above the app folder, but under the migration root, named <c>../</c>-relative to the app
    /// folder, as the fix loop keys those projects (ADR 0207). The build names them by full path.
    /// </summary>
    private static BuildError AboveApp(BuildError error, string appFolder, string migrationRoot)
    {
        if (migrationRoot == Path.GetFullPath(appFolder))
        {
            return error;
        }

        // macOS reports /var/... as /private/var/...: compare without the /private prefix on both sides.
        static string Plain(string path) => path.StartsWith("/private/", StringComparison.Ordinal) ? path["/private".Length..] : path;
        string? Local(string? path) => path is not null && Path.IsPathRooted(path) && IsUnder(Plain(Path.GetFullPath(path)), Plain(migrationRoot))
            ? Path.GetRelativePath(Plain(Path.GetFullPath(appFolder)), Plain(Path.GetFullPath(path))).Replace('\\', '/')
            : path;
        return error with { File = Local(error.File), Project = Local(error.Project) };
    }

    /// <summary>The project paths a <c>.sln</c> or <c>.slnx</c> lists, with <c>/</c> separators.</summary>
    public static IEnumerable<string> SolutionProjects(string solutionText) =>
        System.Text.RegularExpressions.Regex.Matches(solutionText, @"""([^""<>|]+\.(?:cs|vb|fs)proj)""")
            .Select(m => m.Groups[1].Value.Replace('\\', '/'));

    private static bool IsUnder(string folder, string limit) =>
        folder.StartsWith(limit.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static string CommonFolder(string a, string b)
    {
        var (x, y) = (a.Split(Path.DirectorySeparatorChar), b.Split(Path.DirectorySeparatorChar));
        var n = 0;
        while (n < x.Length && n < y.Length && x[n] == y[n])
        {
            n++;
        }

        return string.Join(Path.DirectorySeparatorChar, x.Take(n));
    }

    private static async Task<HiddenCompile> MeasureHiddenAsync(IHiddenErrorCompiler compiler, string appFolder, IReadOnlyList<BuildError> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            return await compiler.CompileAsync(appFolder, errors, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HiddenCompile(0, [], 0, 0, 0) { NotLoaded = [$"the measurement failed: {ex.GetType().Name}: {ex.Message}"] };
        }
    }

    /// <summary>
    /// <c>git archive</c> of the entry's folder at its commit, extracted into <paramref name="work"/>. Reads the clone
    /// without touching its working tree or fetching; a commit the clone does not have is an error.
    /// </summary>
    private async Task<string> CheckOutAsync(CorpusEntry entry, string work, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(corpusClone))
        {
            throw new EvalSetupException($"corpus clone not found: {corpusClone}");
        }

        var path = entry.Path?.Trim('/') ?? string.Empty;
        var support = (entry.Support ?? []).Concat((entry.Ported ?? []).Select(p => p.Path)).Select(s => s.Trim('/')).ToList();
        if ((entry.Ported ?? []).Any(p => p.Project.Split('/').Any(part => part == "..") || p.Project.Contains('\\', StringComparison.Ordinal)))
        {
            throw new EvalSetupException("a ported package's project may not leave its path");
        }

        // The feed has to be one the entry's nuget.config names, so one of its support paths.
        if ((entry.Ported ?? []).FirstOrDefault(p => !(entry.Support ?? []).Select(s => s.Trim('/')).Contains(p.Feed.Trim('/'), StringComparer.Ordinal)) is { } unfed)
        {
            throw new EvalSetupException($"ported package {unfed.Id}'s feed is not one of the entry's support paths: {unfed.Feed}");
        }

        foreach (var each in support.Prepend(path))
        {
            if (each.Split('/').Any(part => part == "..") || each.Contains('\\', StringComparison.Ordinal))
            {
                throw new EvalSetupException($"path may not leave the repo: {each}");
            }
        }

        if (path.Length == 0 && support.Count > 0)
        {
            throw new EvalSetupException("support paths need an entry path: the whole repo is checked out already");
        }

        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-C", corpusClone, "archive", "--format=tar", entry.Commit })
        {
            start.ArgumentList.Add(arg);
        }

        if (path.Length > 0)
        {
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(path);
            foreach (var each in support.Where(s => s.Length > 0))
            {
                start.ArgumentList.Add(each);
            }
        }

        using var process = Process.Start(start) ?? throw new EvalSetupException("could not start git");
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        string? extractError = null;
        try
        {
            await TarFile.ExtractToDirectoryAsync(process.StandardOutput.BaseStream, work, overwriteFiles: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            extractError = ex.Message;
        }

        // When git fails it writes nothing, so the tar read fails too: git's own message says why.
        var killed = false;
        if (extractError is not null && !process.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            process.Kill(entireProcessTree: true);
            killed = true;
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var gitError = (await stderr.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0 && !killed)
        {
            throw new EvalSetupException($"git archive {entry.Commit} {path} failed: {gitError}");
        }

        if (extractError is not null)
        {
            throw new EvalSetupException($"could not extract {path} at {entry.Commit}: {extractError}");
        }

        var appFolder = path.Length == 0 ? work : Path.Combine([work, .. path.Split('/')]);
        return Directory.Exists(appFolder)
            ? appFolder
            : throw new EvalSetupException($"{path} is not a folder at {entry.Commit}");
    }

    /// <summary>
    /// NuGet's packages folder inside <paramref name="work"/>, with the user's own as a fallback: other packages restore
    /// from it without a download, and a ported package is extracted fresh each run (ADR 0102).
    /// </summary>
    private static Dictionary<string, string> PackagesEnvironment(string work, string shared) => new(StringComparer.Ordinal)
    {
        ["NUGET_PACKAGES"] = Path.Combine(work, ".nuget-packages"),
        ["RestoreAdditionalProjectFallbackFolders"] = shared,
    };

    private static string SharedPackagesFolder() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } shared
            ? shared
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    private static string Codes(IReadOnlyList<BuildError> errors) => string.Join(", ", errors
        .GroupBy(e => e.Code, StringComparer.Ordinal)
        .OrderByDescending(g => g.Count())
        .ThenBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Key} x{g.Count()}"));

    private static RunResult Failed(CorpusEntry entry, string reason) =>
        new(entry.Name, Built: false, TestsPassed: false, ReplayClean: false, CostUsd: 0m, Steps: 0, FailureReason: reason)
        {
            NotRun = ["build", .. ChecksNotRun],
        };

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class EvalSetupException(string message) : Exception(message);
}
