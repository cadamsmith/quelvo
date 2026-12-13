using System.Diagnostics;
using System.Text.Json;

namespace Quelvo.Evals;

/// <summary>One version of the eval results: a committed baseline, or a run not committed yet (ADR 0168).</summary>
/// <param name="Commit">The commit's full hash, or null for results not in git yet.</param>
/// <param name="Date">The commit's date, or when the results file was written.</param>
/// <param name="Subject">The commit's subject line, or a label for uncommitted results.</param>
public sealed record EvalSnapshot(string? Commit, DateTimeOffset Date, string Subject, EvalRunSummary Summary);

/// <summary>
/// Reads the history of a committed results file (<c>evals/baselines/corpus.json</c>) from git: every commit that changed
/// it, oldest first (ADR 0168). A version that no longer parses is skipped, with its commit in <see cref="Skipped"/>.
/// </summary>
public sealed class EvalHistory
{
    private EvalHistory(IReadOnlyList<EvalSnapshot> snapshots, IReadOnlyList<string> skipped)
    {
        Snapshots = snapshots;
        Skipped = skipped;
    }

    public IReadOnlyList<EvalSnapshot> Snapshots { get; }

    /// <summary>Short hashes of the commits whose version of the file could not be read.</summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <param name="repository">A folder inside the git repository.</param>
    /// <param name="path">The results file, relative to the repository root (forward slashes).</param>
    /// <param name="working">Results not committed yet, added last; null for none.</param>
    public static async Task<EvalHistory> ReadAsync(string repository, string path, EvalSnapshot? working = null, CancellationToken cancellationToken = default)
    {
        var log = await GitAsync(repository, ["log", "--reverse", "--format=%H%x1f%cI%x1f%s", "--", path], cancellationToken).ConfigureAwait(false);
        var snapshots = new List<EvalSnapshot>();
        var skipped = new List<string>();
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\x1f');
            if (parts.Length < 3)
            {
                continue;
            }

            var (commit, date, subject) = (parts[0], DateTimeOffset.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), parts[2]);
            try
            {
                var json = await GitAsync(repository, ["show", $"{commit}:{path}"], cancellationToken).ConfigureAwait(false);
                if (JsonSerializer.Deserialize<EvalRunSummary>(json, EvalJson.Options) is { Scores: not null } summary)
                {
                    snapshots.Add(new EvalSnapshot(commit, date, subject, summary));
                    continue;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
            }

            skipped.Add(commit[..7]);
        }

        if (working is not null)
        {
            snapshots.Add(working);
        }

        return new EvalHistory(snapshots, skipped);
    }

    /// <summary>The repository root that holds <paramref name="folder"/>, or null when it is not in a git repository.</summary>
    public static async Task<string?> RootAsync(string folder, CancellationToken cancellationToken = default)
    {
        try
        {
            var root = (await GitAsync(folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false)).Trim();
            return root.Length == 0 ? null : root;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string> GitAsync(string folder, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} exited {process.ExitCode}: {(await error.ConfigureAwait(false)).Trim()}");
        }

        return await output.ConfigureAwait(false);
    }
}
