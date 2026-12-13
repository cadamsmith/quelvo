using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Quelvo.Core;
using Quelvo.Replay;
using Quelvo.Report;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo report</c> (ADR 0040): turns the JSON result of one <c>quelvo replay --out</c> run into the migration
/// confidence report, in Markdown (the default) or as one self-contained HTML file.
/// </summary>
public static class ReportCommand
{
    public static Command Build(TextWriter output, TextWriter error)
    {
        var result = new Argument<string>("result") { Description = "JSON result file written by quelvo replay --out." };
        var app = new Option<string>("--app") { Description = "Name of the app, as the report's title shows it.", Required = true };
        var outFile = new Option<string>("--out") { Description = "Write the report to this file instead of standard output." };
        var scan = new Option<string>("--scan") { Description = "JSON from quelvo scan --json on the legacy app; adds route coverage." };
        var date = new Option<string>("--date") { Description = "Date on the report, as yyyy-MM-dd. Default: today (UTC)." };

        var format = new Option<string>("--format") { Description = "markdown (default) or html." };
        format.AcceptOnlyFromAmong("markdown", "html");

        var command = new Command("report", "Generate the migration confidence report from a replay result.");
        command.Arguments.Add(result);
        command.Options.Add(app);
        command.Options.Add(outFile);
        command.Options.Add(scan);
        command.Options.Add(date);
        command.Options.Add(format);
        command.SetAction(parseResult => Run(
            parseResult.GetValue(result)!,
            parseResult.GetValue(app)!,
            parseResult.GetValue(outFile),
            parseResult.GetValue(date),
            output,
            error,
            parseResult.GetValue(scan),
            parseResult.GetValue(format)));
        return command;
    }

    public static int Run(string resultPath, string app, string? outPath, string? date, TextWriter output, TextWriter error, string? scanPath = null, string? format = null)
    {
        if (!File.Exists(resultPath))
        {
            error.WriteLine($"Replay result not found: {resultPath}");
            return 1;
        }

        var reportDate = DateOnly.FromDateTime(DateTime.UtcNow);
        if (date is not null
            && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out reportDate))
        {
            error.WriteLine($"--date must be yyyy-MM-dd: {date}");
            return 1;
        }

        ReplayResult replay;
        try
        {
            replay = ReplayOutput.ReadJsonFile(resultPath);
        }
        catch (JsonException ex)
        {
            error.WriteLine($"Not a replay result file: {resultPath}: {ex.Message}");
            return 1;
        }

        ScanResult? scan = null;
        if (scanPath is not null)
        {
            if (!File.Exists(scanPath))
            {
                error.WriteLine($"Scan result not found: {scanPath}");
                return 1;
            }

            try
            {
                scan = ScanOutput.ReadJson(File.ReadAllText(scanPath));
            }
            catch (JsonException ex)
            {
                error.WriteLine($"Not a scan result file: {scanPath}: {ex.Message}");
                return 1;
            }
        }

        IReportGenerator generator = string.Equals(format, "html", StringComparison.OrdinalIgnoreCase)
            ? new HtmlReportGenerator()
            : new MarkdownReportGenerator();
        var markdown = generator.Generate(new ConfidenceReport(app, reportDate, replay) { Scan = scan });
        if (outPath is null)
        {
            output.Write(markdown);
            return 0;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outPath, markdown);
        output.WriteLine($"Report written to {outPath}");
        return 0;
    }
}
