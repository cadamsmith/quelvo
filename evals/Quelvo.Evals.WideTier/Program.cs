using System.Globalization;
using Quelvo.Evals;

// The wide-tier check from issue #49: scan, then every codemod's idempotency, on an app that is never built or run.
// Usage: Quelvo.Evals.WideTier <app folder> [--json <results file>]
// Exit codes: 0 passed, 1 a codemod threw or was not idempotent (or the scan threw), 2 bad arguments.
if (args.Length is not (1 or 3) || (args.Length == 3 && args[1] != "--json"))
{
    Console.Error.WriteLine("Usage: Quelvo.Evals.WideTier <app folder> [--json <results file>]");
    return 2;
}

if (!Directory.Exists(args[0]))
{
    Console.Error.WriteLine($"Path not found: {args[0]}");
    return 2;
}

var report = WideTierCheck.CreateDefault().Run(args[0]);
if (args.Length == 3)
{
    File.WriteAllText(args[2], report.ToJson());
}

var culture = CultureInfo.InvariantCulture;
Console.WriteLine(string.Create(culture, $"{report.App}: {report.Files} files, {report.ProjectFiles} project files"));
Console.WriteLine(report.Scan.Error is { } scanError
    ? $"Scan threw: {scanError}"
    : string.Create(culture, $"Scan: {report.Scan.Projects} projects, {report.Scan.Findings} findings ({string.Join(", ", report.Scan.FindingsByRule.Select(r => $"{r.Key} x{r.Value}"))})"));

foreach (var (title, steps) in new[] { ("Each codemod alone", report.Alone), ("Chained, in pipeline order", report.Chained) })
{
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine($"  {"Codemod",-28} {"Applicable",10} {"Changed",8} {"Notes",6} {"Failures",9}");
    foreach (var step in steps)
    {
        Console.WriteLine(string.Create(culture,
            $"  {step.Codemod,-28} {step.Applicable,10} {step.Changed,8} {step.Notes,6} {step.Failures.Count,9}{(step.Changed == 0 ? "  (changed nothing)" : "")}"));
    }
}

foreach (var failure in report.Failures)
{
    Console.WriteLine($"FAIL {failure.Codemod} {failure.Kind} {failure.Path}: {failure.Detail}");
}

Console.WriteLine();
Console.WriteLine(report.Passed ? "PASSED" : string.Create(culture, $"FAILED: {report.Failures.Count} codemod failure(s)"));
return report.Passed ? 0 : 1;
