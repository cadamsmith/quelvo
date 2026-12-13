using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Bedrock;
using Quelvo.Agent;
using Quelvo.Llm.Anthropic;

namespace Quelvo.Llm.Anthropic.Tests;

/// <summary>
/// <see cref="AnthropicLlmClient"/> against a stand-in HTTP handler: what it sends and how it reads a reply. No call
/// leaves the machine and no real key is used.
/// </summary>
public class AnthropicLlmClientTests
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

    private static string Reply(string stopReason, string text, string? stopDetails = null) => $$"""
        {
          "id": "msg_stub", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
          "content": [{"type": "text", "text": {{JsonSerializer.Serialize(text)}}}],
          "stop_reason": "{{stopReason}}", "stop_sequence": null, "stop_details": {{stopDetails ?? "null"}},
          "usage": {"input_tokens": 10, "output_tokens": 2}
        }
        """;

    private static (AnthropicLlmClient Client, StubHandler Handler) Create(string responseJson, AnthropicLlmOptions? options = null)
    {
        var handler = new StubHandler(responseJson);
        var sdk = new AnthropicClient { ApiKey = "invented-test-key", HttpClient = new HttpClient(handler), MaxRetries = 0 };
        return (new AnthropicLlmClient(sdk, options), handler);
    }

    [Fact]
    public async Task Returns_the_reply_text()
    {
        var (client, _) = Create(Reply("end_turn", "meaningful"));

        var reply = await client.CompleteAsync("system", "user", TestContext.Current.CancellationToken);

        reply.ShouldBe("meaningful");
    }

    [Fact]
    public async Task Sends_one_message_with_the_system_prompt_model_effort_and_default_fallback()
    {
        var (client, handler) = Create(Reply("end_turn", "ok"));

        await client.CompleteAsync("Pick one.", "Legacy: 12.50, migrated: 12.5", TestContext.Current.CancellationToken);

        var (request, body) = handler.Requests.ShouldHaveSingleItem();
        request.RequestUri!.AbsolutePath.ShouldBe("/v1/messages");
        request.Headers.GetValues("anthropic-beta").ShouldContain(v => v.Contains("server-side-fallback-2026-07-01"));
        var json = JsonDocument.Parse(body).RootElement;
        json.GetProperty("model").GetString().ShouldBe("claude-opus-5-5");
        json.GetProperty("max_tokens").GetInt32().ShouldBe(16000);
        json.GetProperty("system").GetString().ShouldBe("Pick one.");
        json.GetProperty("output_config").GetProperty("effort").GetString().ShouldBe("medium");
        json.GetProperty("fallbacks").GetString().ShouldBe("default");
        json.TryGetProperty("thinking", out _).ShouldBeFalse("Opus 5.5 always thinks; disabling it is a 400");
        var message = json.GetProperty("messages").EnumerateArray().ShouldHaveSingleItem();
        message.GetProperty("role").GetString().ShouldBe("user");
        message.GetProperty("content").GetString().ShouldBe("Legacy: 12.50, migrated: 12.5");
    }

    [Fact]
    public async Task Options_change_the_model_and_effort()
    {
        var (client, handler) = Create(Reply("end_turn", "ok"), new AnthropicLlmOptions { Model = "claude-sonnet-5-5", Effort = "low" });

        await client.CompleteAsync("s", "u", TestContext.Current.CancellationToken);

        var json = JsonDocument.Parse(handler.Requests.ShouldHaveSingleItem().Body).RootElement;
        json.GetProperty("model").GetString().ShouldBe("claude-sonnet-5-5");
        json.GetProperty("output_config").GetProperty("effort").GetString().ShouldBe("low");
    }

    [Fact]
    public async Task A_refusal_that_stands_throws_rather_than_returning_text()
    {
        var (client, _) = Create(Reply("refusal", "", """{"type": "refusal", "category": "cyber", "explanation": null}"""));

        var error = await Should.ThrowAsync<LlmIncompleteException>(
            () => client.CompleteAsync("s", "u", TestContext.Current.CancellationToken));

        error.StopReason.ShouldBe("refusal");
        error.Message.ShouldContain("cyber");
    }

    [Fact]
    public async Task A_reply_cut_off_at_max_tokens_throws_rather_than_returning_part_of_it()
    {
        var (client, _) = Create(Reply("max_tokens", "meaning"));

        var error = await Should.ThrowAsync<LlmIncompleteException>(
            () => client.CompleteAsync("s", "u", TestContext.Current.CancellationToken));

        error.StopReason.ShouldBe("max_tokens");
    }

    [Fact]
    public void A_blank_api_key_is_refused()
    {
        Should.Throw<ArgumentException>(() => AnthropicLlmClient.FromApiKey(" "));
    }

    [Fact]
    public async Task Without_server_side_fallback_neither_the_beta_nor_fallbacks_is_sent()
    {
        // ADR 0134: the platform factories turn it off; it is documented for the Claude API only.
        var (client, handler) = Create(Reply("end_turn", "ok"), new AnthropicLlmOptions { ServerSideFallback = false });

        await client.CompleteAsync("system", "user", TestContext.Current.CancellationToken);

        var (request, body) = handler.Requests.ShouldHaveSingleItem();
        (request.Headers.TryGetValues("anthropic-beta", out var betas) ? betas : []).ShouldNotContain(v => v.Contains("server-side-fallback"));
        JsonDocument.Parse(body).RootElement.TryGetProperty("fallbacks", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Bedrock_requests_go_to_the_region_s_Mantle_endpoint_without_fallback()
    {
        var handler = new StubHandler(Reply("end_turn", "ok"));
        var sdk = new AnthropicBedrockMantleClient(new MantleAwsClientOptions
        {
            ApiKey = "invented-test-key",
            AwsRegion = "eu-west-1",
        }).WithOptions(o => o with { HttpClient = new HttpClient(handler), MaxRetries = 0 });
        var client = new AnthropicLlmClient(sdk, new AnthropicLlmOptions { Model = "anthropic.claude-opus-5-5", ServerSideFallback = false });

        await client.CompleteAsync("system", "user", TestContext.Current.CancellationToken);

        var (request, body) = handler.Requests.ShouldHaveSingleItem();
        request.RequestUri!.Host.ShouldBe("bedrock-mantle.eu-west-1.api.aws");
        var json = JsonDocument.Parse(body).RootElement;
        json.GetProperty("model").GetString().ShouldBe("anthropic.claude-opus-5-5");
        json.TryGetProperty("fallbacks", out _).ShouldBeFalse();
    }

    [Fact]
    public void Vertex_needs_a_project_and_a_region()
    {
        Should.Throw<ArgumentException>(() => AnthropicLlmClient.FromVertex("", "global"));
        Should.Throw<ArgumentException>(() => AnthropicLlmClient.FromVertex("a-project", " "));
    }
}
