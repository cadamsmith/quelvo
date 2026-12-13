using System.CommandLine;
using Quelvo.Agent;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo llm</c> (ADR 0134): says which LLM mode the environment selects and where requests would go. With
/// <c>--check</c>, it sends one fixed test request with no project content in it, to prove the endpoint and its
/// credentials work.
/// </summary>
public static class LlmCommand
{
    /// <summary>The whole of what <c>--check</c> sends: no project, recording or customer content.</summary>
    public const string CheckSystemPrompt = "You answer connection checks. Reply with exactly: ok";

    public const string CheckUserPrompt = "Connection check from quelvo.";

    public static Command Build(TextWriter output, TextWriter error, Func<string, string?>? environment = null)
    {
        var check = new Option<bool>("--check") { Description = "Send one fixed test request (no project content) to the selected endpoint." };
        var command = new Command("llm", "Show which LLM quelvo may use and where requests go (set with QUELVO_LLM; none by default).");
        command.Options.Add(check);
        command.SetAction((parseResult, cancellationToken) =>
            RunAsync(parseResult.GetValue(check), environment ?? Environment.GetEnvironmentVariable, output, error, cancellationToken));
        return command;
    }

    public static async Task<int> RunAsync(bool check, Func<string, string?> environment, TextWriter output, TextWriter error,
        CancellationToken cancellationToken)
    {
        var (setup, problem) = LlmSetup.Read(environment);
        if (setup is null)
        {
            error.WriteLine(problem);
            return 1;
        }

        output.WriteLine($"LLM mode: {setup.Mode}");
        output.WriteLine($"Requests go to: {setup.Destination}");
        if (setup.UsesLlm)
        {
            output.WriteLine($"Model: {setup.Model ?? "the mode's default"}");
            output.WriteLine("What is sent: the judgment's question and the text it is about, such as two differing response values from a replay. "
                             + "See docs/llm-data.md.");
        }

        if (!check)
        {
            return 0;
        }

        if (!setup.UsesLlm)
        {
            output.WriteLine("Check: nothing to check; no LLM is used.");
            return 0;
        }

        try
        {
            var client = setup.CreateClient(environment)!;
            var reply = await client.CompleteAsync(CheckSystemPrompt, CheckUserPrompt, cancellationToken).ConfigureAwait(false);
            output.WriteLine($"Check: the endpoint answered \"{Shorten(reply.Trim())}\".");
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The provider's own message; it names what failed (credentials, region, endpoint) without the secret.
            error.WriteLine($"Check failed: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..80] + "…";
}
