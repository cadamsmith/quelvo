using System.CommandLine;
using System.Text.Json;
using Quelvo.Evals;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo eval-dashboard</c> (ADR 0168): writes the eval's history as one self-contained HTML page, read from every
/// committed version of the baseline. <c>quelvo eval</c> rewrites it after a full run, and the repo's post-merge hook
/// after a pull.
/// </summary>
public static class EvalDashboardCommand
{
    /// <summary>The paths the page reads and writes by default, relative to the repository root.</summary>
    public const string DefaultBaseline = "evals/baselines/corpus.json";
    public const string DefaultManifest = "evals/manifests/corpus.json";
    public const string DefaultOutput = "evals/dashboard.html";

    public static Command Build(TextWriter output, TextWriter error)
    {
        var baseline = new Option<string>("--baseline") { Description = "The committed results file whose history is drawn, relative to the repo root.", DefaultValueFactory = _ => DefaultBaseline };
        var manifest = new Option<string>("--manifest") { Description = "The manifest, for each entry's shapes and expectations, relative to the repo root.", DefaultValueFactory = _ => DefaultManifest };
        var working = new Option<string?>("--working") { Description = "A results file not committed yet (e.g. from quelvo eval --results), drawn as the last version." };
        var outPath = new Option<string>("--out") { Description = "Where to write the page, relative to the repo root.", DefaultValueFactory = _ => DefaultOutput };

        var command = new Command("eval-dashboard", "Write the eval results' history as one HTML page (evals/dashboard.html by default).");
        command.Options.Add(baseline);
        command.Options.Add(manifest);
        command.Options.Add(working);
        command.Options.Add(outPath);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var root = await EvalHistory.RootAsync(Directory.GetCurrentDirectory(), cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                error.WriteLine("Not in a git repository: the page is drawn from the baseline's git history.");
                return 1;
            }

            EvalSnapshot? snapshot = null;
            if (parseResult.GetValue(working) is { } workingPath)
            {
                try
                {
                    snapshot = new EvalSnapshot(null, File.GetLastWriteTimeUtc(workingPath), "Not committed: " + workingPath, EvalRunSummary.Load(workingPath));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
                {
                    error.WriteLine($"Could not read {workingPath}: {ex.Message}");
                    return 1;
                }
            }

            var written = await WriteAsync(root, parseResult.GetValue(baseline)!, parseResult.GetValue(manifest)!, parseResult.GetValue(outPath)!, snapshot, cancellationToken)
                .ConfigureAwait(false);
            output.WriteLine($"Dashboard: {written.Path} ({written.Versions} versions{(written.Skipped.Count > 0 ? $", {written.Skipped.Count} unreadable skipped: {string.Join(", ", written.Skipped)}" : "")})");
            return 0;
        });
        return command;
    }

    public sealed record Written(string Path, int Versions, IReadOnlyList<string> Skipped);

    /// <summary>Reads the history and writes the page. <paramref name="working"/> is skipped when it equals the latest commit's results.</summary>
    public static async Task<Written> WriteAsync(string root, string baseline, string manifest, string output, EvalSnapshot? working, CancellationToken cancellationToken)
    {
        var history = await EvalHistory.ReadAsync(root, baseline.Replace('\\', '/'), null, cancellationToken).ConfigureAwait(false);
        var snapshots = history.Snapshots.ToList();
        if (working is not null && (snapshots.Count == 0 || !Same(snapshots[^1].Summary, working.Summary)))
        {
            snapshots.Add(working);
        }

        CorpusManifest? loaded = null;
        var manifestPath = Path.Combine(root, manifest);
        if (File.Exists(manifestPath))
        {
            try
            {
                loaded = CorpusManifest.Load(manifestPath);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
            }
        }

        var path = Path.Combine(root, output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, EvalDashboard.Render(snapshots, loaded, DateTimeOffset.Now), cancellationToken).ConfigureAwait(false);
        return new Written(path, snapshots.Count, history.Skipped);
    }

    private static bool Same(EvalRunSummary a, EvalRunSummary b) =>
        JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
}
