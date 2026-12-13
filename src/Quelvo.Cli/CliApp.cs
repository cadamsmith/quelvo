using System.CommandLine;
using Quelvo.Analysis;

namespace Quelvo.Cli;

/// <summary>
/// The <c>quelvo</c> command line. <c>scan</c>, <c>migrate</c> (codemods only), <c>replay</c>, <c>replay-suite</c>, <c>stubs</c>,
/// <c>report</c> and <c>eval</c> (codemods and build only) do real work so far.
/// </summary>
public static class CliApp
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var root = new RootCommand("Quelvo: migrate legacy .NET Framework apps to modern .NET and prove they behave the same.");
        root.Subcommands.Add(BuildScan(output, error));
        root.Subcommands.Add(MigrateCommand.Build(output, error));
        root.Subcommands.Add(ReplayCommand.Build(output, error));
        root.Subcommands.Add(ReplaySuiteCommand.Build(output, error));
        root.Subcommands.Add(StubsCommand.Build(output, error));
        root.Subcommands.Add(ReportCommand.Build(output, error));
        root.Subcommands.Add(EvalCommand.Build(output, error));
        root.Subcommands.Add(EvalDashboardCommand.Build(output, error));
        root.Subcommands.Add(EvalProgressCommand.Build(output, error));
        root.Subcommands.Add(LlmCommand.Build(output, error));

        return root.Parse(args).Invoke(new InvocationConfiguration { Output = output, Error = error });
    }

    private static Command BuildScan(TextWriter output, TextWriter error)
    {
        var path = new Argument<string>("path") { Description = "Folder containing the legacy solution or projects." };
        var json = new Option<bool>("--json") { Description = "Write the result as JSON instead of tables." };

        var command = new Command("scan", "Inventory projects and packages and flag known migration blockers.");
        command.Arguments.Add(path);
        command.Options.Add(json);
        command.SetAction(parseResult =>
        {
            var target = parseResult.GetValue(path)!;
            if (!Directory.Exists(target))
            {
                error.WriteLine($"Path not found: {target}");
                return 1;
            }

            var result = ScanPipeline.CreateDefault().Run(target);
            if (parseResult.GetValue(json))
            {
                ScanOutput.WriteJson(result, output);
            }
            else
            {
                ScanOutput.WriteTables(result, output);
            }

            return 0;
        });
        return command;
    }
}
