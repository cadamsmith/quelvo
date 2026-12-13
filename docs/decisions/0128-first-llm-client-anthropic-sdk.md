# 0128: The first `ILlmClient` is Claude through the official Anthropic SDK, in its own project

Date: 2026-12-07

## Context

Milestone 2 (#3) lists "First `ILlmClient` implementation (key from environment / user-secrets)". The agent-loop item
depends on it. `ILlmClient` has one method, `CompleteAsync(systemPrompt, userPrompt)`. Its only caller is
`LlmDecisionModel`, and no command calls that yet.

`docs/architecture.md` says the agent is provider-agnostic. A later #3 line, "LLM data control", asks for the
customer's own endpoint (Azure OpenAI, Bedrock, local) and a mode with no LLM.

The owner chose the provider for this first implementation on 2026-12-07: the official Anthropic SDK.

## Decision

- **A new project, `src/Quelvo.Llm.Anthropic`, with `AnthropicLlmClient : ILlmClient`.** It references Agent; Agent
  does not reference it. Each later provider gets its own project the same way.
- **The official `Anthropic` NuGet package** (13.18.0), not hand-written HTTP.
- **One request per call.** The system prompt and a single user message go to the Messages API, with no tools and no
  conversation. The reply's text blocks are joined and returned.
- **Defaults, all in `AnthropicLlmOptions`:**
  - the model is `claude-opus-5-5`;
  - `max_tokens` is 16000, enough for a whole reply without streaming;
  - effort is `medium`, set explicitly.

  Thinking is left out of the request: Opus 5.5 always thinks, and disabling it returns a 400.
- **Server-side fallback is on** (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`). A refused request is
  served again inside the same call by the model the API recommends for that refusal's category.
- **A reply that isn't whole throws `LlmIncompleteException`**, a new provider-neutral type next to `ILlmClient` in
  Agent. That covers a refusal that still stands and a reply cut off at `max_tokens`. Partial or empty text is never
  returned as an answer. `StopReason` says which case it was.
- **Credentials.** There's no host yet, so nothing reads user-secrets. The first host (CLI or eval runner) reads the
  key with its `UserSecretsId` and passes it to `FromApiKey`.
  - `FromEnvironment()` uses the SDK's own lookup: `ANTHROPIC_API_KEY`, then a profile from `ant auth login`.
  - `FromApiKey(key)` takes a key the host reads from user-secrets.
  - Nothing is read from a committed file, logged or stored.
- **`LlmDecisionModel` treats `LlmIncompleteException` like an off-menu reply.** It returns no answer, which goes to
  a person. It still doesn't guess.
- **API errors stay the SDK's typed exceptions**, after the SDK's own retries (2 by default).

## Consequences

- The agent loop can now be built against a real model.
- Agent and its tests stay provider-free. The client's tests are in their own project,
  `tests/Quelvo.Llm.Anthropic.Tests`. Swapping providers means writing another `ILlmClient` project, not changing
  callers.
- 6 tests in `Quelvo.Llm.Anthropic.Tests` run the client against a stand-in HTTP handler, with no network and an invented key.
  They check:
  - what is sent: model, `max_tokens`, system prompt, one user message, effort, the fallback beta and
    `fallbacks: "default"`, and no `thinking`;
  - that options change the model and effort;
  - that a refusal and a `max_tokens` stop throw;
  - that a blank key is refused.
- Live check, 2026-12-07, from a throwaway script through `FromEnvironment()` with an `ant auth login` profile. The
  first try was refused with 400 "credit balance is too low": the organization had no credits yet. After credits were
  added, the same request was accepted: the beta endpoint with `fallbacks: "default"`, the fallback beta and
  `output_config.effort`. Asked whether `12.50` vs `12.5` in a JSON price is a meaningful difference, the client
  returned `harmless` in 1.3 s, and `LlmDecisionModel` returned it as a typed answer at the placeholder confidence
  (0.5). Nothing in the repo calls the client yet.
- Not covered yet:
  - the customer's own endpoint: the SDK's Bedrock, Vertex and Foundry clients could sit behind the same class, but
    Azure OpenAI and local servers need another implementation;
  - a mode with no LLM;
  - the note on what leaves the machine.

  All three belong to the "LLM data control" line.
- Server-side fallback is documented for the Claude API and Google Cloud. A platform client added later needs the
  SDK's fallback handler instead.
