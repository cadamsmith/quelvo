# What leaves the machine: quelvo and LLMs

For customers, and for anyone deciding whether quelvo may run on their code. Decided in
[ADR 0134](decisions/0134-llm-data-control.md).

## By default, nothing

Quelvo uses no LLM unless `QUELVO_LLM` is set. In that mode (`none`), every judgment an LLM could make goes to a
person instead, and quelvo makes no request to any model. As of this note, scanning, codemods (`quelvo migrate`),
recording, replay, reports and evals are deterministic and never call an LLM, whatever the mode. So is the build → fix
loop's first part ([ADR 0146](decisions/0146-build-fix-loop-deterministic-fixers-first.md)). The agent loop's LLM step,
not built yet, will be the first to; this note will say what it sends when it does.

`quelvo llm` prints the mode and where requests would go. `quelvo llm --check` sends one fixed test request with no
project content in it ("Connection check from quelvo.") to prove the endpoint and its credentials work.

## What an LLM is used for, and what it is sent

An LLM makes one narrow judgment at a time, through `LlmDecisionModel`. Each request holds:

- a system prompt naming the kind of judgment and the allowed answers, such as `harmless` or `meaningful`;
- the question, with the text it is about.

For a replay difference, that text is the differing values from the legacy and migrated responses, such as two prices
or two lines of markup. **Those values come from the customer's running apps, not from the recording.** Replay sends
the recorded requests to both apps and compares what they answer now, from their own databases. The recorder scrubs
secrets and personal data from what it records, but that does not reach these responses. If the apps run against a
copy of real data, a member's name on a page can be in a value that is sent.

As of this note, nothing in quelvo asks for a judgment yet; only `quelvo llm --check` sends a request. Each caller, when
it is added, gets its exact payload listed here before it ships. Today no request carries source code, whole
recordings, connection strings, keys or cookies.

## Where requests go

| `QUELVO_LLM` | Where requests go | Whose account | Credentials (read by the provider's SDK) |
|---|---|---|---|
| `none` (default) | Nowhere | None | None |
| `claude` | The Claude API (`api.anthropic.com`) | An Anthropic organization | `ANTHROPIC_API_KEY`, or an `ant auth login` profile |
| `bedrock` | Amazon Bedrock, in one AWS region | The customer's AWS account | `AWS_REGION`, then `AWS_BEARER_TOKEN_BEDROCK` or the AWS credential chain |
| `vertex` | Google Cloud Vertex AI | The customer's Google Cloud project | `ANTHROPIC_VERTEX_PROJECT_ID`, `CLOUD_ML_REGION`, Application Default Credentials |
| `foundry` | Microsoft Foundry | The customer's Azure resource | `ANTHROPIC_FOUNDRY_RESOURCE`, with `ANTHROPIC_FOUNDRY_API_KEY` or Azure Identity |
| `openai-compatible` | `QUELVO_LLM_ENDPOINT`: Azure OpenAI's v1 endpoint, or a server on the customer's own network (Ollama, vLLM, LM Studio) | Whoever runs that endpoint | `QUELVO_LLM_API_KEY` if it needs one |

`QUELVO_LLM_MODEL` sets the model: a Bedrock model ID, a Foundry or Azure deployment name, or a local model's name.

With a local server, requests do not leave the customer's network. How long a cloud provider keeps requests, and
whether it trains on them, is set by that provider's terms and the customer's agreement with it. Quelvo does not change
either.

## What quelvo itself keeps

Nothing. Quelvo does not log, store or print prompts, replies or credentials, except that `quelvo llm --check` prints
the reply to its own test request. Keys stay in the environment or the
provider's own credential store, never in a file in the repository.
