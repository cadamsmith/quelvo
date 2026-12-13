# 0134: LLM data control: no LLM by default, the customer's own endpoint, and a note on what leaves the machine

Date: 2026-12-08

## Context

Milestone 2 (#3) lists "LLM data control": the customer's own LLM endpoint (Azure OpenAI, Bedrock, local), a mode with
no LLM, and a one-page note on what leaves the machine. ADR 0128 added the first `ILlmClient`, Claude through the
official Anthropic SDK, and left all three parts open. Nothing calls an LLM yet: the only caller of `ILlmClient` is
`LlmDecisionModel`, and no command uses it.

The owner chose the scope on 2026-12-08:
- Claude on the Claude API, Amazon Bedrock, Google Cloud Vertex AI and Microsoft Foundry, through the official
  Anthropic packages;
- one client on the official OpenAI .NET package for any OpenAI-compatible endpoint, which covers Azure OpenAI and
  local servers.

Checked before designing:
- The Anthropic C# SDK has no platform clients in its core package. They are separate packages: `Anthropic.Bedrock`
  1.1.1 (`AnthropicBedrockMantleClient`, Bedrock's Messages endpoint), `Anthropic.Vertex` 1.0.5 and `Anthropic.Foundry`
  1.0.1. All three depend on Anthropic 13.18.0, the version quelvo already pins, and each client derives from
  `AnthropicClient`.
- Server-side fallback (`fallbacks: "default"`, ADR 0128) is documented only for the Claude API and Claude Models on
  Google Cloud (Anthropic managed), not for Bedrock, Vertex AI or Foundry.

## Decision

- **No LLM by default.** `QUELVO_LLM` selects the mode: `none` (the default), `claude`, `bedrock`, `vertex`,
  `foundry` or `openai-compatible`. In `none`, the decision model is the new `PersonDecisionModel`, which never answers,
  so every judgment goes to a person and no request is made. This is a mode, not a stub: it is what a customer runs
  until they choose an endpoint.
- **`LlmSetup`** (CLI) reads the mode and builds the client or the decision model. `QUELVO_LLM_MODEL` sets the
  model. `openai-compatible` needs `QUELVO_LLM_ENDPOINT` (http or https) and `QUELVO_LLM_MODEL`, and takes
  `QUELVO_LLM_API_KEY` if the endpoint needs one. Vertex needs `ANTHROPIC_VERTEX_PROJECT_ID` and `CLOUD_ML_REGION`.
  Every other credential stays in the provider SDK's own variables and credential chain. A missing or unknown setting is
  an error that names it.
- **One `AnthropicLlmClient` for all four Claude endpoints.** It now takes `IAnthropicClient`, and has factories
  `FromBedrock` (model `anthropic.claude-opus-5-5`), `FromVertex` and `FromFoundry`. Each platform factory turns off
  server-side fallback (`AnthropicLlmOptions.ServerSideFallback`). When it is off, neither the beta header nor
  `fallbacks` is sent at all (an explicit null would still serialize as `"fallbacks": null`). A refusal on a platform
  throws `LlmIncompleteException`, so the judgment goes to a person. The SDK's client-side fallback handler is not used.
- **A new project, `src/Quelvo.Llm.OpenAI`, with `OpenAICompatibleLlmClient`** on the official `OpenAI` package
  (2.15.0), with the endpoint set by the customer. It sends one system and one user message, with no tools. A reply cut
  off at the token limit, one the content filter stopped, or a refusal throws `LlmIncompleteException`, as with Claude.
  A local server with no key gets a placeholder bearer token, which it ignores.
- **`quelvo llm`** prints the mode, where requests go, the model, and what is sent. **`quelvo llm --check`** sends one
  fixed request with no project content in it, to prove the endpoint and its credentials work. It exits 1 on a bad
  setting and 2 when the check fails.
- **`docs/llm-data.md`** is the note on what leaves the machine. It says what is sent to the model. That includes
  replay values, which come from the customer's running apps and their data at replay time, not from the scrubbed
  recording. It also says what no request carries today, where each mode sends requests, whose account each one runs
  in, that quelvo keeps nothing, and that nothing asks for a judgment yet. Each new caller adds its exact payload there
  before it ships.
- **No user-secrets.** ADR 0128 expected the first host to read a key from user-secrets. The CLI is that host, and it
  reads only the environment and each provider's own credential chain. User-secrets is a development-time store tied to
  a project, and a CLI installed on a customer's server has neither. `AnthropicLlmClient.FromApiKey` stays for a host
  that has one.

## Consequences

- Tests, all offline against stand-in HTTP handlers:
  - without fallback, neither the beta nor `fallbacks` is sent;
  - a Bedrock request goes to `bedrock-mantle.<region>.api.aws` with the `anthropic.` model ID;
  - Vertex needs a project and a region;
  - the OpenAI-compatible request (URL, bearer key, two messages, no tools), the no-key placeholder, and the three
    incomplete-reply cases;
  - the mode is read with errors for unknown or missing settings, the default is the no-LLM decision model, and the
    output of `quelvo llm`.
- Live check, 2026-12-08: `QUELVO_LLM=claude quelvo llm --check` with an `ant auth login` profile answered "ok". With no
  setting, `quelvo llm` printed mode `none`. **Bedrock, Vertex AI, Foundry, Azure OpenAI and a local server were not run
  live**: they need the customer's or the owner's cloud accounts, or a local model server, and none was available here.
  Their request shapes are covered only by the stand-in tests above. Run `quelvo llm --check` on each before relying on it.
- Azure OpenAI is reached through its v1 endpoint with the OpenAI package, which sends the key as a bearer token. An
  Azure resource that only accepts Entra ID tokens is not covered.
- The first command that asks for a judgment must read `LlmSetup`, and its data must be added to `docs/llm-data.md`.
- Two new providers' packages: `Anthropic.Bedrock` brings the AWS SDK, `Anthropic.Vertex` Google's auth libraries, and
  `Anthropic.Foundry` Azure.Identity. They load only into the CLI and the provider projects, never into Agent.
