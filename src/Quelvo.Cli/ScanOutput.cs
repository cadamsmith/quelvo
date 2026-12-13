using System.Text.Json;
using System.Text.Json.Serialization;
using Quelvo.Core;

namespace Quelvo.Cli;

public static class ScanOutput
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ScanResult ReadJson(string json) =>
        JsonSerializer.Deserialize<ScanResult>(json, JsonOptions) ?? throw new JsonException("The scan file holds no result.");

    public static void WriteJson(ScanResult result, TextWriter output) =>
        output.WriteLine(JsonSerializer.Serialize(result, JsonOptions));

    public static void WriteTables(ScanResult result, TextWriter output)
    {
        var inventory = result.Inventory;
        output.WriteLine($"Scanned: {inventory.RootPath}");
        output.WriteLine($"Solutions: {inventory.Solutions.Count}   Projects: {inventory.Projects.Count}   Findings: {result.Findings.Count}");
        foreach (var solution in inventory.Solutions)
        {
            output.WriteLine($"  {solution}");
        }

        output.WriteLine();
        output.WriteLine("PROJECTS");
        WriteTable(
            output,
            ["Project", "Lang", "Format", "Target", "Packages", "Lines", "Views", "Ctrl", "Actions", "Largest ctrl"],
            inventory.Projects.Select(p => new[]
            {
                p.Path,
                p.Language,
                p.Format switch
                {
                    ProjectFormat.OldStyle => "old-style",
                    ProjectFormat.SdkStyle => "SDK-style",
                    _ => "unknown",
                },
                p.TargetFrameworks.Count > 0 ? string.Join(";", p.TargetFrameworks) : "?",
                Number(p.Packages.Count),
                Number(p.Size?.SourceLines),
                Number(p.Size?.Views),
                Number(p.Size?.Controllers),
                Number(p.Size?.Actions),
                Number(p.Size?.LargestControllerLines),
            }));

        output.WriteLine();
        output.WriteLine("PACKAGES");
        WriteTable(
            output,
            ["Project", "Package", "Version", "Source"],
            inventory.Projects.SelectMany(p => p.Packages.Select(k => new[] { p.Name, k.Id, k.Version, k.Source })));

        output.WriteLine();
        output.WriteLine("BLOCKERS");
        WriteTable(
            output,
            ["Sev", "Rule", "Project", "Where", "Finding"],
            result.Findings.Select(f => new[]
            {
                f.Severity switch
                {
                    Severity.High => "HIGH",
                    Severity.Medium => "MED",
                    Severity.Low => "LOW",
                    _ => "INFO",
                },
                f.RuleId,
                f.ProjectPath is null ? "" : Path.GetFileNameWithoutExtension(f.ProjectPath),
                f.Location ?? "",
                f.Title,
            }));

        if (result.Effort is { } effort)
        {
            output.WriteLine();
            output.WriteLine($"EFFORT  {effort.Band} ({effort.Points} points). {effort.Note}");
            WriteTable(
                output,
                ["Project", "Band", "Points", "Findings", "Size"],
                effort.Projects.Select(p => new[]
                {
                    p.ProjectPath,
                    p.Band.ToString(),
                    Number(p.Points),
                    Number(p.FindingPoints),
                    Number(p.SizePoints),
                }));
        }
    }

    private static string Number(int? value) =>
        value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    private static void WriteTable(TextWriter output, string[] headers, IEnumerable<string[]> rows)
    {
        var all = rows.ToList();
        if (all.Count == 0)
        {
            output.WriteLine("  (none)");
            return;
        }

        var widths = headers
            .Select((header, i) => Math.Max(header.Length, all.Max(row => row[i].Length)))
            .ToArray();

        string Line(string[] cells) =>
            "  " + string.Join("  ", cells.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd();

        output.WriteLine(Line(headers));
        output.WriteLine(Line([.. widths.Select(w => new string('-', w))]));
        foreach (var row in all)
        {
            output.WriteLine(Line(row));
        }
    }
}
