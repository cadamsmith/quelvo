using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenAI;
using Quelvo.Agent;
using Quelvo.Llm.OpenAI;

namespace Quelvo.Llm.OpenAI.Tests;

/// <summary>
/// <see cref="OpenAICompatibleLlmClient"/> against a stand-in HTTP handler (ADR 0134): what it sends and how it reads a
/// reply. No call leaves the machine and no real key is used.
/// </summary>
public class OpenAICompatibleLlmClientTests
{
    private sealed class StubHandler(string responseJson) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseJson, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string finishReason, string? text, string? refusal = null) => $$$"""
        {
          "id": "chatcmpl-stub", "object": "chat.completion", "created": 1765000000, "model": "stub-model",
          "choices": [{"index": 0, "finish_reason": "{{{finishReason}}}",
            "message": {"role": "assistant", "content": {{{JsonSerializer.Serialize(text)}}}, "refusal": {{{JsonSerializer.Serialize(refusal)}}}}}],
          "usage": {"prompt_tokens": 10, "completion_tokens": 2, "total_tokens": 12}
        }
        """;

    private static (OpenAICompatibleLlmClient Client, StubHandler Handler) Create(string responseJson, string endpoint = "http://localhost:11434/v1/",
        string? apiKey = null)
    {
        var handler = new StubHandler(responseJson);
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)), RetryPolicy = new ClientRetryPolicy(0) };
        return (OpenAICompatibleLlmClient.Create(new Uri(endpoint), "stub-model", apiKey, clientOptions: options), handler);
    }

    [Fact]
    public async Task Sends_a_system_and_a_user_message_to_the_endpoint_and_returns_the_reply()
    {
        var (client, handler) = Create(Reply("stop", "harmless"), "https://example-resource.openai.azure.com/openai/v1/", "invented-test-key");

        var reply = await client.CompleteAsync("Pick one.", "Legacy: 12.50, migrated: 12.5", TestContext.Current.CancellationToken);

        reply.ShouldBe("harmless");
        var (request, body) = handler.Requests.ShouldHaveSingleItem();
        request.RequestUri!.ToString().ShouldBe("https://example-resource.openai.azure.com/openai/v1/chat/completions");
        request.Headers.Authorization!.Parameter.ShouldBe("invented-test-key");
        var json = JsonDocument.Parse(body).RootElement;
        json.GetProperty("model").GetString().ShouldBe("stub-model");
        var messages = json.GetProperty("messages").EnumerateArray().ToList();
        messages.Select(m => m.GetProperty("role").GetString()).ShouldBe(["system", "user"]);
        messages[1].GetProperty("content").ToString().ShouldContain("12.50");
        json.TryGetProperty("tools", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task A_local_server_without_a_key_gets_a_placeholder()
    {
        var (client, handler) = Create(Reply("stop", "ok"));

        await client.CompleteAsync("s", "u", TestContext.Current.CancellationToken);

        handler.Requests.ShouldHaveSingleItem().Request.Headers.Authorization!.Parameter.ShouldBe("no-key");
    }

    [Theory]
    [InlineData("length", "max_tokens")]
    [InlineData("content_filter", "content_filter")]
    public async Task A_reply_that_is_not_whole_throws(string finishReason, string stopReason)
    {
        var (client, _) = Create(Reply(finishReason, "partial"));

        var ex = await Should.ThrowAsync<LlmIncompleteException>(() => client.CompleteAsync("s", "u", TestContext.Current.CancellationToken));

        ex.StopReason.ShouldBe(stopReason);
    }

    [Fact]
    public async Task A_refusal_throws()
    {
        var (client, _) = Create(Reply("stop", null, "I can't help with that."));

        var ex = await Should.ThrowAsync<LlmIncompleteException>(() => client.CompleteAsync("s", "u", TestContext.Current.CancellationToken));

        ex.StopReason.ShouldBe("refusal");
    }
}
