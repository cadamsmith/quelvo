using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>What building one app folder gave: whether every build passed, the distinct errors, and why it failed when no error line says so.</summary>
public sealed record BuildOutcome(bool Succeeded, IReadOnlyList<string> Targets, IReadOnlyList<BuildError> Errors, string? Failure = null)
{
    /// <summary>
    /// Packages restore could only take as a .NET Framework build (NU1701), as <c>Id Version (project)</c>: the build may
    /// pass while the package fails when the app runs (ADR 0185).
    /// </summary>
    public IReadOnlyList<string> FrameworkPackages { get; init; } = [];
}

/// <summary>Builds a migrated app folder. Behind an interface so runner tests need no SDK or network.</summary>
/// <remarks><c>environment</c> adds variables to the <c>dotnet</c> process, such as its own NuGet packages folder (ADR 0102).</remarks>
public interface IAppBuilder
{
    Task<BuildOutcome> BuildAsync(string appFolder, IReadOnlyDictionary<string, string>? environment = null, CancellationToken cancellationToken = default);

    /// <summary>Packs <paramref name="project"/> at <paramref name="version"/> into <paramref name="output"/>, as a client publishes to its feed.</summary>
    Task<BuildOutcome> PackAsync(string project, string version, string output, IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the built app's tests (ADR 0147), writing TRX files under <paramref name="resultsFolder"/>. Counts are null when
    /// no test ran at all: <c>dotnet test</c> exits 0 when no project has a test SDK and adapter, so its exit code proves nothing.
    /// </summary>
    Task<TestOutcome> TestAsync(string appFolder, string resultsFolder, IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default);
}

/// <summary>The solutions tested, the summed counts (null when no test ran), and why it failed when it gave no results.</summary>
public sealed record TestOutcome(IReadOnlyList<string> Targets, TestCounts? Counts, string? Failure = null);

/// <summary>
/// Runs <c>dotnet build</c> on each solution at the top of the app folder (ADR 0074). The app's own
/// <c>Directory.Build.props</c> and <c>global.json</c> apply; the caller keeps the folder outside this repo so ours do not.
/// </summary>
/// <param name="nuGetAudit">
/// False passes <c>-p:NuGetAudit=false</c> to restore, build and pack, overriding the app's own setting without touching its
/// files. The eval does this (ADR 0150): NuGet's vulnerability audit reads advisories from nuget.org, which change with no
/// change to the app or to Quelvo, so with it on a baseline would show regressions nobody made. <c>quelvo migrate</c> keeps it on.
/// </param>
/// <param name="frameworkPackagesAsErrors">
/// False passes <c>-p:WarningsNotAsErrors=NU1701</c>, so a package restored from its .NET Framework build stays a
/// warning in an app that treats warnings as errors, and the build goes on to show its compile errors. The eval does
/// this (ADR 0167). <c>quelvo migrate</c> keeps NU1701 as the app has it: for a customer it is a finding. The global
/// property replaces an app's own <c>WarningsNotAsErrors</c> list; no corpus app sets one.
/// </param>
public sealed class DotnetBuilder(bool nuGetAudit = true, bool frameworkPackagesAsErrors = true) : IAppBuilder
{
    /// <summary>Variables a parent <c>dotnet</c> (such as <c>dotnet test</c>) sets, which would point the child build at the wrong SDK.</summary>
    private static readonly string[] InheritedMsBuildVariables =
        ["MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly"];

    public async Task<BuildOutcome> PackAsync(string project, string version, string output, IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var folder = Path.GetDirectoryName(project)!;
        var (exitCode, text) = await RunAsync(folder, ["pack", Path.GetFileName(project), $"-p:Version={version}", "-o", output, .. GlobalArguments], environment, cancellationToken)
            .ConfigureAwait(false);
        var errors = BuildOutputParser.Parse(text, folder);
        return new BuildOutcome(exitCode == 0, [Path.GetFileName(project)], errors,
            exitCode == 0 || errors.Count > 0 ? null : $"dotnet pack exited {exitCode} with no error lines");
    }

    public async Task<BuildOutcome> BuildAsync(string appFolder, IReadOnlyDictionary<string, string>? environment = null, CancellationToken cancellationToken = default)
    {
        var targets = Solutions(appFolder);
        if (targets.Count == 0)
        {
            return new BuildOutcome(false, [], [], "no .sln or .slnx file at the top of the app folder");
        }

        var succeeded = true;
        var errors = new List<BuildError>();
        var failures = new List<string>();
        var frameworkPackages = new List<string>();
        foreach (var target in targets)
        {
            var (exitCode, output) = await RunAsync(appFolder, ["build", target, .. GlobalArguments], environment, cancellationToken).ConfigureAwait(false);
            var parsed = BuildOutputParser.Parse(output, appFolder);
            errors.AddRange(parsed);
            frameworkPackages.AddRange(BuildOutputParser.FrameworkPackages(output, appFolder));
            if (exitCode != 0)
            {
                succeeded = false;
                if (parsed.Count == 0)
                {
                    failures.Add($"dotnet build {target} exited {exitCode} with no error lines");
                }
            }
        }

        return new BuildOutcome(succeeded, targets, [.. errors.Distinct()
            .OrderBy(e => e.Project, StringComparer.Ordinal).ThenBy(e => e.File, StringComparer.Ordinal).ThenBy(e => e.Line)
            .ThenBy(e => e.Code, StringComparer.Ordinal).ThenBy(e => e.Message, StringComparer.Ordinal)], failures.Count == 0 ? null : string.Join("; ", failures))
        {
            // One entry per package: with a project when restore named one, else bare.
            FrameworkPackages = [.. frameworkPackages.Distinct(StringComparer.Ordinal)
                .Where(p => p.Contains(" (", StringComparison.Ordinal) || !frameworkPackages.Any(q => q.StartsWith(p + " (", StringComparison.Ordinal)))
                .Order(StringComparer.Ordinal)],
        };
    }

    public async Task<TestOutcome> TestAsync(string appFolder, string resultsFolder, IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var targets = Solutions(appFolder);
        var failures = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var results = Path.Combine(resultsFolder, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var (exitCode, _) = await RunAsync(appFolder, ["test", targets[i], "--no-build", "--logger", "trx", "--results-directory", results],
                environment, cancellationToken).ConfigureAwait(false);
            if (exitCode != 0 && !(Directory.Exists(results) && Directory.EnumerateFiles(results, "*.trx", SearchOption.AllDirectories).Any()))
            {
                failures.Add($"dotnet test {targets[i]} exited {exitCode} with no test results");
            }
        }

        var trx = Directory.Exists(resultsFolder) ? Directory.EnumerateFiles(resultsFolder, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList() : [];
        return new TestOutcome(targets, TrxReader.Read(trx.Select(File.ReadAllText)), failures.Count == 0 ? null : string.Join("; ", failures));
    }

    /// <summary>The global properties the eval sets (ADRs 0150, 0167), or nothing when the app's own settings stay.</summary>
    private string[] GlobalArguments =>
        [.. nuGetAudit ? [] : new[] { "-p:NuGetAudit=false" }, .. frameworkPackagesAsErrors ? [] : new[] { "-p:WarningsNotAsErrors=NU1701" }];

    internal static List<string> Solutions(string appFolder) => [.. Directory.EnumerateFiles(appFolder)
        .Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        .Select(f => Path.GetFileName(f)!)
        .Order(StringComparer.Ordinal)];

    /// <summary>
    /// The <c>dotnet</c> to run builds and tests with: the host this process runs on, so the SDK is the one Quelvo was
    /// started with, not whichever <c>dotnet</c> comes first on <c>PATH</c> (ADR 0173). Run as <c>dotnet quelvo.dll</c>,
    /// that is this process. Run through its native launcher (<c>dotnet run</c>, an installed tool), it is the
    /// <c>dotnet</c> in <c>DOTNET_ROOT_&lt;ARCH&gt;</c> or <c>DOTNET_ROOT</c>, where the launcher found the runtime.
    /// Otherwise plain <c>dotnet</c>, from <c>PATH</c>.
    /// </summary>
    public static string DotnetHost(string? processPath, Func<string, string?> environment, string architecture)
    {
        var exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (processPath is not null && string.Equals(Path.GetFileName(processPath), exe, StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        foreach (var name in new[] { $"DOTNET_ROOT_{architecture}", "DOTNET_ROOT" })
        {
            if (environment(name) is { Length: > 0 } root && File.Exists(Path.Combine(root, exe)))
            {
                return Path.Combine(root, exe);
            }
        }

        return "dotnet";
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string folder, IReadOnlyList<string> command,
        IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(DotnetHost(Environment.ProcessPath, Environment.GetEnvironmentVariable,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()))
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // No node reuse: each folder is thrown away, and a lingering MSBuild node could hold the redirected output open.
        foreach (var arg in command.Concat(["-nologo", "-v:q", "-nodeReuse:false", "-clp:NoSummary"]))
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in InheritedMsBuildVariables)
        {
            start.Environment.Remove(name);
        }

        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder().Append(await stdout.ConfigureAwait(false)).AppendLine().Append(await stderr.ConfigureAwait(false));
        return (process.ExitCode, text.ToString());
    }
}

/// <summary>
/// Reads MSBuild's canonical error lines: <c>file(line,col): subcategory error CODE: message [project]</c>, with file, position,
/// subcategory and project optional. The subcategory is free text such as <c>Solution file</c> (ADR 0152).
/// </summary>
public static partial class BuildOutputParser
{
    [GeneratedRegex(@"^\s*(?:(?<file>.+?)(?:\((?<line>\d+)(?:,\d+)*\))?\s*:\s*)?(?:[A-Za-z][A-Za-z ]*?\s+)?error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[(?<project>[^\]]+)\])?\s*$")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"warning\s+NU1701\s*:\s*Package '(?<package>[^']+)' was restored using .*?(?:\[(?<project>[^\]]+)\])?\s*$")]
    private static partial Regex FrameworkPackageLine();

    /// <summary>
    /// NU1701's packages in <paramref name="output"/>: those restore could only take as a .NET Framework build, as
    /// <c>Id Version (project)</c> with the project relative to <paramref name="root"/> (ADR 0185).
    /// </summary>
    public static IReadOnlyList<string> FrameworkPackages(string output, string root)
    {
        var packages = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            if (FrameworkPackageLine().Match(line.TrimEnd('\r')) is { Success: true } match)
            {
                // NU1701 is reported once per restore of the solution, so the bracket names the .sln: the package is the finding.
                var project = match.Groups["project"].Success ? RelativePath(match.Groups["project"].Value.Trim(), root) : null;
                var entry = match.Groups["package"].Value
                            + (project is null || project.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || project.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
                                ? ""
                                : $" ({project})");
                if (!packages.Contains(entry, StringComparer.Ordinal))
                {
                    packages.Add(entry);
                }
            }
        }

        return packages;
    }

    /// <summary>The distinct errors in <paramref name="output"/>, in first-seen order, with paths made relative to <paramref name="root"/>.</summary>
    public static IReadOnlyList<BuildError> Parse(string output, string root)
    {
        var errors = new List<BuildError>();
        foreach (var line in output.Split('\n'))
        {
            var match = ErrorLine().Match(line.TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            var file = match.Groups["file"].Success ? RelativePath(match.Groups["file"].Value.Trim(), root) : null;
            var project = match.Groups["project"].Success ? RelativePath(match.Groups["project"].Value, root) : null;

            // A line about a project file with no [project] suffix (a restore error) names its own project.
            if (project is null && file is not null && file.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
            {
                project = file;
            }

            var error = new BuildError(
                match.Groups["code"].Value,
                project,
                file is null || file == "MSBUILD" ? null : file,
                match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture) : null,
                StripRoot(match.Groups["message"].Value, root));
            if (!errors.Contains(error))
            {
                errors.Add(error);
            }
        }

        return errors;
    }

    /// <summary>
    /// Makes <paramref name="error"/> carry nothing of this machine when the app folder sits inside a larger work folder, as
    /// an eval entry with support paths does (ADR 0152). A path under <paramref name="workRoot"/> but outside
    /// <paramref name="appFolder"/> becomes relative to the app folder (<c>../tools/...</c>), in the file, project and
    /// message alike. A file outside the work folder, such as the SDK's <c>NuGet.targets</c>, keeps only its name.
    /// </summary>
    public static BuildError Relocate(BuildError error, string appFolder, string workRoot)
    {
        var up = Path.GetRelativePath(Path.GetFullPath(appFolder), Path.GetFullPath(workRoot)).Replace('\\', '/');
        string Swap(string text)
        {
            var result = text;
            foreach (var prefix in Prefixes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workRoot))))
            {
                result = result.Replace(prefix + '/', up + '/', StringComparison.Ordinal)
                    .Replace(prefix + '\\', up + '/', StringComparison.Ordinal);
            }

            return result;
        }

        string? Place(string? path) => path is null || !Path.IsPathRooted(path) ? path
            : Swap(path) is var swapped && !Path.IsPathRooted(swapped) ? swapped.Replace('\\', '/')
            : Path.GetFileName(path);

        return error with { File = Place(error.File), Project = Place(error.Project), Message = Swap(error.Message) };
    }

    /// <summary>A path relative to the app folder, with forward slashes; a path outside it stays as written.</summary>
    private static string RelativePath(string path, string root)
    {
        var stripped = StripRoot(path, root);
        return Path.IsPathRooted(stripped) ? stripped : stripped.Replace('\\', '/');
    }

    /// <summary>Removes the app folder wherever it appears, so results do not carry the machine's temp folder.</summary>
    private static string StripRoot(string text, string root)
    {
        var result = text;
        foreach (var prefix in Prefixes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))))
        {
            result = result.Replace(prefix + '/', string.Empty, StringComparison.Ordinal)
                .Replace(prefix + '\\', string.Empty, StringComparison.Ordinal);
        }

        return result;
    }

    /// <summary>
    /// The root, and on macOS also with and without <c>/private</c>, since temp paths come out both ways. Longest first,
    /// so stripping the short form never leaves half of the long one behind.
    /// </summary>
    private static IEnumerable<string> Prefixes(string root)
    {
        if (root.StartsWith("/private/", StringComparison.Ordinal))
        {
            yield return root;
            yield return root["/private".Length..];
        }
        else if (root.StartsWith('/'))
        {
            yield return "/private" + root;
            yield return root;
        }
        else
        {
            yield return root;
        }
    }
}
