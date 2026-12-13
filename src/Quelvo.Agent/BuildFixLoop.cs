using Quelvo.Core;

namespace Quelvo.Agent;

/// <summary>One build of the app: whether it succeeded, its distinct errors, and why it failed when it gave no error lines.</summary>
public sealed record BuildAttempt(bool Succeeded, IReadOnlyList<BuildError> Errors, string? Failure = null)
{
    /// <summary>Packages restored only as a .NET Framework build (NU1701), as <c>Id Version (project)</c> (ADR 0185).</summary>
    public IReadOnlyList<string> FrameworkPackages { get; init; } = [];
}

/// <summary>A change a fixer made to one project file, for the run's log.</summary>
public sealed record BuildFix(string Fixer, string Path, string Summary);

/// <summary>
/// What the loop did: the last build, how many builds it ran, the fixes it applied, and why it stopped
/// (<see cref="BuildFixLoop.Built"/> when the build succeeded).
/// </summary>
public sealed record BuildFixResult(BuildAttempt Last, int Builds, IReadOnlyList<BuildFix> Fixes, string StopReason);

/// <summary>
/// The build → fix part of the agent loop (ADR 0146): build, hand the errors to deterministic <see cref="IBuildFixer"/>s,
/// write their changes, build again. It stops when the build succeeds, when no fixer changes anything, when a round of
/// fixes leaves the errors as they were, or after <c>maxRounds</c> rounds of fixes. What is left goes to a person: there is
/// no LLM step yet, and nothing leaves the machine.
/// </summary>
/// <remarks>
/// Fixers only see project files. A change that adds or removes warning suppression (<c>NoWarn</c>,
/// <c>WarningsAsErrors</c>, <c>TreatWarningsAsErrors</c>, <c>NuGetAudit</c>, ...) is refused: a restore warning such as a
/// framework-only package or a known vulnerability is a finding, never something to silence.
/// </remarks>
/// <remarks>Solution fixers (ADR 0200) run first, on the <c>.sln</c> and <c>.slnx</c> files at the top of the app folder.</remarks>
public sealed class BuildFixLoop(IReadOnlyList<IBuildFixer> fixers, int maxRounds = 5, IReadOnlyList<ISolutionFixer>? solutionFixers = null)
{
    /// <summary>
    /// The folder whose project files the fixers may change, when it is wider than the app folder: a solution can build
    /// projects above it (ADR 0207). Projects outside the app folder are keyed <c>../</c>-relative to it, as the build's
    /// errors must name them. Unset, only the app folder's projects.
    /// </summary>
    public string? ProjectsRoot { get; init; }

    public const string Built = "built";
    public const string NoFixerApplies = "no fixer changes anything for the remaining errors";
    public const string FixesChangedNothing = "a round of fixes left the build's errors as they were";
    public const string NoErrorLines = "the build failed with no error lines";

    public static string RoundCapReached(int rounds) => $"stopped after {rounds} rounds of fixes";

    /// <summary>Settings that hide warnings or errors. A fixer may not change how often any of them appears in a project file.</summary>
    public static IReadOnlyList<string> SuppressionSettings { get; } =
        ["NoWarn", "WarningsAsErrors", "WarningsNotAsErrors", "TreatWarningsAsErrors", "NuGetAudit", "WarningLevel", "MSBuildTreatWarningsAsErrors"];

    public async Task<BuildFixResult> RunAsync(string appFolder, Func<CancellationToken, Task<BuildAttempt>> build,
        CancellationToken cancellationToken = default)
    {
        var fixes = new List<BuildFix>();
        var attempt = await build(cancellationToken).ConfigureAwait(false);
        var builds = 1;
        for (var round = 0; ; round++)
        {
            if (attempt.Succeeded)
            {
                return new BuildFixResult(attempt, builds, fixes, Built);
            }

            if (attempt.Errors.Count == 0)
            {
                return new BuildFixResult(attempt, builds, fixes, NoErrorLines);
            }

            if (round == maxRounds)
            {
                return new BuildFixResult(attempt, builds, fixes, RoundCapReached(maxRounds));
            }

            var applied = Apply(appFolder, attempt.Errors);
            if (applied.Count == 0)
            {
                return new BuildFixResult(attempt, builds, fixes, NoFixerApplies);
            }

            fixes.AddRange(applied);
            var next = await build(cancellationToken).ConfigureAwait(false);
            builds++;
            if (!next.Succeeded && next.Errors.Count > 0 && next.Errors.ToHashSet().SetEquals(attempt.Errors))
            {
                return new BuildFixResult(next, builds, fixes, FixesChangedNothing);
            }

            attempt = next;
        }
    }

    /// <summary>Runs every fixer over the project files once, in order, each on the previous one's output, and writes what changed.</summary>
    private List<BuildFix> Apply(string appFolder, IReadOnlyList<BuildError> errors)
    {
        var applied = ApplySolutionFixers(appFolder, errors);
        var original = LoadProjects(appFolder, ProjectsRoot);
        var current = new Dictionary<string, string>(original, StringComparer.Ordinal);
        foreach (var fixer in fixers)
        {
            var output = fixer.Fix(current, errors);
            var accepted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, text) in output.Changed)
            {
                if (!current.TryGetValue(path, out var before) || before == text || ChangesSuppression(before, text))
                {
                    continue;
                }

                current[path] = text;
                accepted.Add(path);
            }

            applied.AddRange(output.Fixes.Where(f => accepted.Contains(f.Path)));
        }

        foreach (var (path, text) in current)
        {
            if (text != original[path])
            {
                File.WriteAllText(Path.Combine([appFolder, .. path.Split('/')]), text);
            }
        }

        return applied;
    }

    private List<BuildFix> ApplySolutionFixers(string appFolder, IReadOnlyList<BuildError> errors)
    {
        var applied = new List<BuildFix>();
        var solutions = Directory.EnumerateFiles(appFolder)
            .Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetFileName(f), File.ReadAllText, StringComparer.Ordinal);
        if (solutions.Count == 0)
        {
            return applied;
        }

        var current = new Dictionary<string, string>(solutions, StringComparer.Ordinal);
        foreach (var fixer in solutionFixers ?? BuildFixers.Solution)
        {
            var output = fixer.Fix(current, errors, path => File.Exists(Path.GetFullPath(Path.Combine(appFolder, path))));
            var accepted = output.Changed.Where(c => current.TryGetValue(c.Key, out var before) && before != c.Value).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var path in accepted)
            {
                current[path] = output.Changed[path];
            }

            applied.AddRange(output.Fixes.Where(f => accepted.Contains(f.Path)));
        }

        foreach (var (path, text) in current.Where(c => c.Value != solutions[c.Key]))
        {
            File.WriteAllText(Path.Combine(appFolder, path), text);
        }

        return applied;
    }

    private static bool ChangesSuppression(string before, string after) =>
        SuppressionSettings.Any(s => Count(before, s) != Count(after, s));

    private static int Count(string text, string setting)
    {
        var count = 0;
        for (var at = text.IndexOf(setting, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(setting, at + setting.Length, StringComparison.OrdinalIgnoreCase))
        {
            count++;
        }

        return count;
    }

    /// <summary>Every project file under the app folder outside <c>bin</c> and <c>obj</c>, by path relative to it with forward slashes.</summary>
    public static IReadOnlyDictionary<string, string> LoadProjects(string appFolder, string? projectsRoot = null)
    {
        var projects = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(projectsRoot ?? appFolder, "*.*proj", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(appFolder, file).Replace('\\', '/');
            var parts = relative.Split('/');
            if (parts[..^1].Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("obj", StringComparison.OrdinalIgnoreCase))
                || !(relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
                     || relative.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            projects[relative] = File.ReadAllText(file);
        }

        return projects;
    }
}
