using Quelvo.Agent;
using Quelvo.Llm.Anthropic;
using Quelvo.Llm.OpenAI;

namespace Quelvo.Cli;

/// <summary>
/// Which LLM quelvo may use, read from the environment (ADR 0134). <c>QUELVO_LLM</c> picks the mode; with none set, no
/// LLM is used and every judgment goes to a person. Credentials stay in each provider's own variables or credential
/// store, and are never written to a file or printed.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term><c>none</c> (default)</term><description>No LLM.</description></item>
/// <item><term><c>claude</c></term><description>The Claude API: <c>ANTHROPIC_API_KEY</c> or an <c>ant auth login</c> profile.</description></item>
/// <item><term><c>bedrock</c></term><description>Amazon Bedrock: <c>AWS_REGION</c> and the AWS credential chain.</description></item>
/// <item><term><c>vertex</c></term><description>Google Cloud Vertex AI: <c>ANTHROPIC_VERTEX_PROJECT_ID</c>, <c>CLOUD_ML_REGION</c> and Application Default Credentials.</description></item>
/// <item><term><c>foundry</c></term><description>Microsoft Foundry: <c>ANTHROPIC_FOUNDRY_RESOURCE</c> with <c>ANTHROPIC_FOUNDRY_API_KEY</c> or Azure Identity.</description></item>
/// <item><term><c>openai-compatible</c></term><description>Azure OpenAI or a local server: <c>QUELVO_LLM_ENDPOINT</c>, <c>QUELVO_LLM_MODEL</c>, and <c>QUELVO_LLM_API_KEY</c> if it needs one.</description></item>
/// </list>
/// <c>QUELVO_LLM_MODEL</c> also overrides the Claude model (a Bedrock model ID, or a Foundry deployment name).
/// </remarks>
public sealed record LlmSetup(string Mode, string? Model, string? Endpoint)
{
    public const string ModeVariable = "QUELVO_LLM";

    private static readonly string[] Modes = ["none", "claude", "bedrock", "vertex", "foundry", "openai-compatible"];

    /// <summary>The setup <paramref name="environment"/> describes, or an error that says what is missing.</summary>
    public static (LlmSetup? Setup, string? Error) Read(Func<string, string?> environment)
    {
        var mode = environment(ModeVariable)?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(mode))
        {
            mode = "none";
        }

        if (!Modes.Contains(mode))
        {
            return (null, $"{ModeVariable}={mode} is not a mode. Use one of: {string.Join(", ", Modes)}.");
        }

        var model = environment("QUELVO_LLM_MODEL")?.Trim() is { Length: > 0 } m ? m : null;
        switch (mode)
        {
            case "vertex" when Missing(environment, "ANTHROPIC_VERTEX_PROJECT_ID", "CLOUD_ML_REGION") is { } missing:
                return (null, $"{ModeVariable}=vertex needs {missing}.");
            case "openai-compatible":
                if (Missing(environment, "QUELVO_LLM_ENDPOINT", "QUELVO_LLM_MODEL") is { } absent)
                {
                    return (null, $"{ModeVariable}=openai-compatible needs {absent}.");
                }

                var endpoint = environment("QUELVO_LLM_ENDPOINT")!.Trim();
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
                {
                    return (null, $"QUELVO_LLM_ENDPOINT={endpoint} is not an http(s) URL.");
                }

                return (new LlmSetup(mode, model, endpoint), null);
        }

        return (new LlmSetup(mode, model, null), null);
    }

    /// <summary>The setup the process environment describes.</summary>
    public static (LlmSetup? Setup, string? Error) FromEnvironment() => Read(Environment.GetEnvironmentVariable);

    public bool UsesLlm => Mode != "none";

    /// <summary>Where requests go, in a sentence for the console.</summary>
    public string Destination => Mode switch
    {
        "none" => "nowhere: no LLM is used, and every judgment goes to a person",
        "claude" => "the Claude API (api.anthropic.com), run by Anthropic",
        "bedrock" => "Amazon Bedrock, in your AWS account and region",
        "vertex" => "Google Cloud Vertex AI, in your Google Cloud project",
        "foundry" => "Microsoft Foundry, in your Azure resource",
        _ => $"{Endpoint}, the OpenAI-compatible server you named",
    };

    /// <summary>The client this setup describes, or null for the no-LLM mode.</summary>
    public ILlmClient? CreateClient(Func<string, string?> environment)
    {
        var claude = Model is null ? null : new AnthropicLlmOptions { Model = Model };
        return Mode switch
        {
            "none" => null,
            "claude" => AnthropicLlmClient.FromEnvironment(claude),
            "bedrock" => AnthropicLlmClient.FromBedrock(options: claude),
            "vertex" => AnthropicLlmClient.FromVertex(environment("ANTHROPIC_VERTEX_PROJECT_ID")!.Trim(), environment("CLOUD_ML_REGION")!.Trim(), claude),
            "foundry" => AnthropicLlmClient.FromFoundry(claude),
            _ => OpenAICompatibleLlmClient.Create(new Uri(Endpoint!), Model!, environment("QUELVO_LLM_API_KEY")),
        };
    }

    /// <summary>The decision model for this setup: a person in the no-LLM mode, the LLM otherwise.</summary>
    public IDecisionModel CreateDecisionModel(Func<string, string?> environment) =>
        CreateClient(environment) is { } client ? new LlmDecisionModel(client) : new PersonDecisionModel();

    private static string? Missing(Func<string, string?> environment, params string[] names) =>
        names.Where(n => string.IsNullOrWhiteSpace(environment(n))).ToList() is { Count: > 0 } missing ? string.Join(" and ", missing) : null;
}
