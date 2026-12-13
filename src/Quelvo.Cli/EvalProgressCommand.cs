using System.CommandLine;
using System.Text.Json;
using Quelvo.Evals;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo eval-progress</c> (ADR 0223): adds eval runs to the progress file the site's /evals page draws. The nightly
/// workflow adds its run with <c>--results</c>; <c>--from-git</c> adds every committed version of a baseline, as when the
/// history was first imported. Paths are relative to the current folder.
/// </summary>
public static class EvalProgressCommand
{
    public static Command Build(TextWriter output, TextWriter error)
    {
        var history = new Option<string?>("--history") { Description = "An existing progress file to add to. A missing file starts an empty history." };
        var manifest = new Option<string>("--manifest") { Description = "The manifest: only its entries are kept.", DefaultValueFactory = _ => EvalDashboardCommand.DefaultManifest };
        var results = new Option<string?>("--results") { Description = "A results file from quelvo eval --results, added as one run." };
        var commit = new Option<string?>("--commit") { Description = "The quelvo commit that produced --results." };
        var source = new Option<string>("--source") { Description = "What --results is: nightly or baseline.", DefaultValueFactory = _ => "nightly" };
        var date = new Option<DateTimeOffset?>("--date") { Description = "When --results was produced. Defaults to the file's last write time." };
        var fromGit = new Option<string?>("--from-git") { Description = "A baseline file in the git repository holding the current folder: every committed version is added." };
        var noCommits = new Option<bool>("--no-commits") { Description = "With --from-git: leave out commit hashes, and mark the runs as archive (a private repo's history)." };
        var outPath = new Option<string>("--out") { Description = "Where to write the progress file.", Required = true };

        var command = new Command("eval-progress", "Add eval runs to the progress file the site's /evals page draws.");
        foreach (var option in new Option[] { history, manifest, results, commit, source, date, fromGit, noCommits, outPath })
        {
            command.Options.Add(option);
        }

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            try
            {
                var loaded = CorpusManifest.Load(parseResult.GetValue(manifest)!);
                var previous = parseResult.GetValue(history) is { } historyPath ? EvalProgressFile.LoadOrNull(historyPath) : null;
                var added = new List<ProgressPoint>();

                if (parseResult.GetValue(fromGit) is { } baseline)
                {
                    var root = await EvalHistory.RootAsync(Directory.GetCurrentDirectory(), cancellationToken).ConfigureAwait(false);
                    if (root is null)
                    {
                        error.WriteLine("--from-git needs the current folder to be in a git repository.");
                        return 1;
                    }

                    var relative = Path.GetRelativePath(root, Path.GetFullPath(baseline)).Replace('\\', '/');
                    var read = await EvalHistory.ReadAsync(root, relative, null, cancellationToken).ConfigureAwait(false);
                    var anonymous = parseResult.GetValue(noCommits);
                    added.AddRange(read.Snapshots.Select(s => EvalProgress.Point(s.Summary, s.Date, anonymous ? null : s.Commit?[..7],
                        anonymous ? "archive" : "baseline")));
                }

                if (parseResult.GetValue(results) is { } resultsPath)
                {
                    var when = parseResult.GetValue(date) ?? new DateTimeOffset(File.GetLastWriteTimeUtc(resultsPath), TimeSpan.Zero);
                    var sha = parseResult.GetValue(commit);
                    added.Add(EvalProgress.Point(EvalRunSummary.Load(resultsPath), when, sha?[..Math.Min(7, sha.Length)], parseResult.GetValue(source)!));
                }

                // An import (--from-git) keeps only today's entries; nightly runs keep every entry's cells.
                var merged = EvalProgress.Merge(previous, loaded, added, keepOtherEntries: parseResult.GetValue(fromGit) is null);
                var path = parseResult.GetValue(outPath)!;
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
                {
                    Directory.CreateDirectory(folder);
                }

                await File.WriteAllTextAsync(path, merged.ToJson() + "\n", cancellationToken).ConfigureAwait(false);
                output.WriteLine($"Progress: {path} ({merged.Points.Count} runs, {merged.Entries.Count} entries)");
                return 0;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or InvalidOperationException)
            {
                error.WriteLine($"eval-progress failed: {ex.Message}");
                return 1;
            }
        });
        return command;
    }
}
