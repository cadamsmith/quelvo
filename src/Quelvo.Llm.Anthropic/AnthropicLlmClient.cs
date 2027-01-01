using Anthropic;
using Anthropic.Bedrock;
using Anthropic.Foundry;
using Anthropic.Models.Beta.Messages;
using Anthropic.Vertex;
using Quelvo.Agent;

namespace Quelvo.Llm.Anthropic;

/// <summary>Settings for <see cref="AnthropicLlmClient"/>. The defaults are what ADR 0128 chose.</summary>
public sealed record AnthropicLlmOptions
{
    /// <summary>Claude Opus 5.5.</summary>
    public string Model { get; init; } = "claude-opus-5-5";

    /// <summary>Room for a whole reply without streaming; a reply cut off here throws.</summary>
    public int MaxTokens { get; init; } = 16000;

    /// <summary>Thinking depth. Set explicitly: Opus 5.5's own default is medium too, but the default can move.</summary>
    public string Effort { get; init; } = "medium";

    /// <summary>
    /// Ask the API to serve a refused request again with the model it recommends (<c>fallbacks: "default"</c>). Documented
    /// for the Claude API only, so the Bedrock, Vertex and Foundry factories turn it off (ADR 0134).
    /// </summary>
    public bool ServerSideFallback { get; init; } = true;
}

/// <summary>
/// The first <see cref="ILlmClient"/> (ADR 0128): Claude through the official Anthropic SDK, on the Claude API or, in the
/// customer's own cloud account, Amazon Bedrock, Google Cloud Vertex AI or Microsoft Foundry (ADR 0134). One request per
/// call, no tools, no conversation. Credentials are the SDK's own: <c>ANTHROPIC_API_KEY</c>, or a profile from
/// <c>ant auth login</c>; <see cref="FromApiKey"/> takes one from user-secrets. Nothing is logged or stored here.
/// </summary>
/// <remarks>
/// On the Claude API, a refused request goes to the model the API recommends for its category, inside the same call
/// (server-side fallback, <c>fallbacks: "default"</c>). The platforms do not document it, so there it is off. A refusal that still stands, or a reply cut off at <see
/// cref="AnthropicLlmOptions.MaxTokens"/>, throws <see cref="LlmIncompleteException"/>. API errors are the SDK's
/// typed exceptions, after its own retries.
/// </remarks>
public sealed class AnthropicLlmClient(IAnthropicClient client, AnthropicLlmOptions? options = null) : ILlmClient
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly AnthropicLlmOptions _options = options ?? new AnthropicLlmOptions();

    /// <summary>A client with the SDK's own credentials: <c>ANTHROPIC_API_KEY</c>, or an <c>ant auth login</c> profile.</summary>
    public static AnthropicLlmClient FromEnvironment(AnthropicLlmOptions? options = null) => new(new AnthropicClient(), options);

    /// <summary>A client with a key from user-secrets or another configuration source. Never a committed file.</summary>
    public static AnthropicLlmClient FromApiKey(string apiKey, AnthropicLlmOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        return new(new AnthropicClient { ApiKey = apiKey }, options);
    }

    /// <summary>
    /// Claude on Amazon Bedrock, through its Messages endpoint (Mantle), in the customer's own AWS account (ADR 0134).
    /// Credentials and region are the SDK's: <c>AWS_BEARER_TOKEN_BEDROCK</c>, or the default AWS chain
    /// (<c>AWS_PROFILE</c>, instance roles), and <c>AWS_REGION</c> when <paramref name="region"/> is null. Bedrock model
    /// IDs take an <c>anthropic.</c> prefix, which is the default model here.
    /// </summary>
    public static AnthropicLlmClient FromBedrock(string? region = null, AnthropicLlmOptions? options = null) =>
        new(new AnthropicBedrockMantleClient(new MantleAwsClientOptions { AwsRegion = region }),
            OnPlatform(options, "anthropic.claude-opus-5-5"));

    /// <summary>
    /// Claude on Google Cloud Vertex AI, in the customer's own project (ADR 0134). Credentials are Application Default
    /// Credentials (<c>gcloud auth application-default login</c>, or the service account the host runs as).
    /// </summary>
    public static AnthropicLlmClient FromVertex(string projectId, string region, AnthropicLlmOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        return new(new AnthropicVertexClient(new AnthropicVertexCredentials(region, projectId)), OnPlatform(options, "claude-opus-5-5"));
    }

    /// <summary>
    /// Claude on Microsoft Foundry, in the customer's own Azure resource (ADR 0134). Credentials are the SDK's:
    /// <c>ANTHROPIC_FOUNDRY_RESOURCE</c> with <c>ANTHROPIC_FOUNDRY_API_KEY</c>, or Azure Identity. The model is the
    /// deployment's name.
    /// </summary>
    public static AnthropicLlmClient FromFoundry(AnthropicLlmOptions? options = null) =>
        new(new AnthropicFoundryClient(DefaultAnthropicFoundryCredentials.FromEnv()
                ?? throw new InvalidOperationException("Foundry needs ANTHROPIC_FOUNDRY_RESOURCE, with ANTHROPIC_FOUNDRY_API_KEY or Azure Identity.")),
            OnPlatform(options, "claude-opus-5-5"));

    // Server-side fallback is documented for the Claude API only; a refusal on a platform goes to a person instead.
    private static AnthropicLlmOptions OnPlatform(AnthropicLlmOptions? options, string defaultModel) =>
        (options ?? new AnthropicLlmOptions { Model = defaultModel }) with { ServerSideFallback = false };

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        var request = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = systemPrompt,
            Messages = [new BetaUserMessageParam { Content = userPrompt }],
            OutputConfig = new BetaOutputConfig { Effort = _options.Effort },
        };
        if (_options.ServerSideFallback)
        {
            // Left unset otherwise: a null would still be sent as "fallbacks": null.
            request = request with { Betas = [FallbackBeta], Fallbacks = new Default() };
        }

        var response = await client.Beta.Messages.Create(request, cancellationToken).ConfigureAwait(false);

        if (response.StopReason == BetaStopReason.Refusal)
        {
            // StopDetails is a union over the stop reasons.
            var category = (response.StopDetails?.TryPickRefusal(out var refusal) == true ? refusal.Category?.Raw() : null) ?? "none given";
            throw new LlmIncompleteException($"The model declined the request (category: {category}).") { StopReason = "refusal" };
        }

        if (response.StopReason == BetaStopReason.MaxTokens)
        {
            throw new LlmIncompleteException($"The reply was cut off at {_options.MaxTokens} output tokens.") { StopReason = "max_tokens" };
        }

        return string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
    }
}
