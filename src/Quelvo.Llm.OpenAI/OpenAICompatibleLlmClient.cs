using System.ClientModel;
using OpenAI;
using OpenAI.Chat;
using Quelvo.Agent;

namespace Quelvo.Llm.OpenAI;

/// <summary>Settings for <see cref="OpenAICompatibleLlmClient"/>.</summary>
public sealed record OpenAICompatibleLlmOptions
{
    /// <summary>Room for a whole reply; a reply cut off here throws.</summary>
    public int MaxTokens { get; init; } = 16000;
}

/// <summary>
/// An <see cref="ILlmClient"/> for any server that speaks OpenAI's chat completions API at an endpoint the customer chooses
/// (ADR 0134): Azure OpenAI's v1 endpoint (<c>https://&lt;resource&gt;.openai.azure.com/openai/v1/</c>), or a server on
/// their own machines such as Ollama, vLLM or LM Studio. Through the official OpenAI .NET package. One request per call:
/// a system message and a user message, no tools.
/// </summary>
/// <remarks>
/// A reply cut off at <see cref="OpenAICompatibleLlmOptions.MaxTokens"/>, one the server's content filter stopped, or a
/// refusal throws <see cref="LlmIncompleteException"/>, as with Claude: partial text is never an answer.
/// </remarks>
public sealed class OpenAICompatibleLlmClient(ChatClient client, OpenAICompatibleLlmOptions? options = null) : ILlmClient
{
    private readonly OpenAICompatibleLlmOptions _options = options ?? new OpenAICompatibleLlmOptions();

    /// <summary>
    /// A client for <paramref name="endpoint"/>. <paramref name="apiKey"/> is sent as a bearer token; a local server that
    /// needs none gets a placeholder, which it ignores.
    /// </summary>
    public static OpenAICompatibleLlmClient Create(Uri endpoint, string model, string? apiKey, OpenAICompatibleLlmOptions? options = null,
        OpenAIClientOptions? clientOptions = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var settings = clientOptions ?? new OpenAIClientOptions();
        settings.Endpoint = endpoint;
        var key = string.IsNullOrWhiteSpace(apiKey) ? "no-key" : apiKey;
        return new(new ChatClient(model, new ApiKeyCredential(key), settings), options);
    }

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        ChatMessage[] messages = [new SystemChatMessage(systemPrompt), new UserChatMessage(userPrompt)];
        var completion = (await client.CompleteChatAsync(messages, new ChatCompletionOptions { MaxOutputTokenCount = _options.MaxTokens },
            cancellationToken).ConfigureAwait(false)).Value;

        if (!string.IsNullOrEmpty(completion.Refusal))
        {
            throw new LlmIncompleteException("The model declined the request.") { StopReason = "refusal" };
        }

        if (completion.FinishReason == ChatFinishReason.ContentFilter)
        {
            throw new LlmIncompleteException("The server's content filter stopped the reply.") { StopReason = "content_filter" };
        }

        if (completion.FinishReason == ChatFinishReason.Length)
        {
            throw new LlmIncompleteException($"The reply was cut off at {_options.MaxTokens} output tokens.") { StopReason = "max_tokens" };
        }

        return string.Concat(completion.Content.Where(p => p.Kind == ChatMessageContentPartKind.Text).Select(p => p.Text));
    }
}
