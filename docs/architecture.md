# Architecture

## Principles

- **Deterministic first, LLM second.** Mechanical changes (SDK-style csproj, namespaces, package swaps,
  `web.config` → `appsettings.json`) are Roslyn/XML codemods: fast, cheap, repeatable. The LLM handles judgment calls.
- **The model isn't the product.** There is no model training. The moat is (a) the eval suite, (b) the library of
  codemods and recipes, and (c) the replay verification engine.
- **Everything measurable.** Every agent run is scored by the eval harness.
- **Vendor-neutral.** Verification must work on code migrated by anyone.
- **Never store or leak customer code or secrets.** Scrub secrets and PII at record time. Customer code never enters this repo.

See [ADR 0003](decisions/0003-deterministic-first.md).

## Components

| Component | Project | Responsibility | State today |
|---|---|---|---|
| **Core** | `src/Quelvo.Core` | Shared domain model: solution/project inventory, findings, severities, migration plan, run results. No heavy dependencies. | Real (small) |
| **Analysis** | `src/Quelvo.Analysis` | Roslyn + MSBuild/XML inspection: project inventory, target frameworks, old-style vs SDK-style, NuGet packages (+ modern-equivalent status), legacy pattern detection (counts + locations), blocker ranking, effort estimate. Powers the free scanner and the assessment. | Inventory, packages, an 8-rule package table, code and view patterns, file patterns (EDMX, `.aspx`), `Web.config` structure, project size (lines, views, controllers, actions), ranking, and a relative effort band per project and per scan (ADR 0141; uncalibrated, not hours). |
| **Codemods** | `src/Quelvo.Codemods` | Deterministic rewrites: SDK-style conversion, TFM bump, package replacement map, namespace moves, config migration, `Global.asax` → `Program.cs`, etc. Each codemod is idempotent and unit-tested with before/after fixtures. | 44 codemods in `CodemodPipeline.Default`: static files to `wwwroot` ([ADR 0081](decisions/0081-static-files-to-wwwroot-and-gone-namespace-usings.md)), SDK-style conversion, package map, dropping unused packages with no modern build ([ADR 0155](decisions/0155-drop-unused-framework-only-packages.md)), TFM bump, BinaryFormatter compat ([ADR 0078](decisions/0078-binaryformatter-compat-codemod.md)), ASP.NET Core's framework reference for libraries built on `System.Web` ([ADR 0095](decisions/0095-aspnetcore-framework-reference-for-system-web-libraries.md)), `HttpContext.Current` in those libraries as a static accessor ([ADR 0096](decisions/0096-httpcontext-current-static-accessor-in-libraries.md); in a web project's static code: [ADR 0113](decisions/0113-static-httpcontext-current-in-web-projects.md); `#if DEBUG` reads, `IsDebuggingEnabled` and `MapPath` in static code: [ADR 0126](decisions/0126-debug-only-httpcontext-and-static-mappath-through-the-request.md)), their request members ([ADR 0097](decisions/0097-request-members-in-libraries.md); through an alias, user agent and server variables: [ADR 0118](decisions/0118-httpcontext-alias-and-header-members.md)), `IHtmlString` ([ADR 0098](decisions/0098-ihtmlstring-to-ihtmlcontent-in-libraries.md)), `HttpException` ([ADR 0099](decisions/0099-httpexception-shim-in-libraries.md)) `IHttpModule` ([ADR 0100](decisions/0100-ihttpmodule-to-middleware-in-libraries.md)) and `FormsAuthentication.SetAuthCookie` ([ADR 0101](decisions/0101-forms-signin-to-cookie-signin-in-libraries.md); `<forms>` to cookie authentication in `Program.cs`: [ADR 0123](decisions/0123-forms-to-cookie-authentication-config.md); ticket sign-in, sign-out and `UserData` in controllers: [ADR 0124](decisions/0124-forms-ticket-sign-in-in-controllers.md)), `JavaScriptSerializer.Deserialize` to Newtonsoft.Json ([ADR 0093](decisions/0093-javascriptserializer-to-newtonsoft.md); `Serialize` with its dates and escaping: [ADR 0121](decisions/0121-javascriptserializer-serialize-settings.md)), the application cache to `MemoryCache.Default` ([ADR 0094](decisions/0094-httpruntime-cache-to-memorycache.md)), packages for .NET Framework namespaces that are packages on .NET 10 ([ADR 0159](decisions/0159-shared-failures-caching-allowhtml-web-configuration.md)), dropping `[AllowHtml]` (ADR 0159), HTML helper extensions to `IHtmlHelper` and `HtmlString` ([ADR 0161](decisions/0161-directory-services-packages-and-mvc-html-helpers.md)), `WriteTo` for `IHtmlString` classes and `RouteValueDictionary` to ASP.NET Core ([ADR 0162](decisions/0162-ihtmlstring-writeto-and-routevaluedictionary.md)), MVC API moves ([Authorize] usings: [ADR 0088](decisions/0088-authorization-attribute-usings.md); `Json(..., AllowGet)`: [ADR 0092](decisions/0092-json-allowget-dropped.md); status descriptions: [ADR 0104](decisions/0104-status-description-dropped.md); the service locator in controllers: [ADR 0112](decisions/0112-dependency-resolver-in-controllers.md); filter types: [ADR 0117](decisions/0117-mvc-filter-types-using.md)), custom results' `ExecuteResult` ([ADR 0120](decisions/0120-action-result-execute-async.md)), `AuthorizeAttribute` subclasses to authorization filters ([ADR 0125](decisions/0125-authorize-attribute-subclasses-as-authorization-filters.md)), Web API 2 controllers ([ADR 0075](decisions/0075-webapi2-controllers-codemod.md); several templates and areas: [ADR 0114](decisions/0114-every-web-api-template-on-each-action.md); filters, handlers and output: [ADR 0115](decisions/0115-web-api-filters-handlers-and-output.md)), `Global.asax`/`App_Start` → `Program.cs` ([ADR 0076](decisions/0076-global-asax-to-program-codemod.md), Autofac: [ADR 0079](decisions/0079-autofac-container-in-program.md), [ADR 0083](decisions/0083-autofac-config-class-unused-providers-request-scope.md), [ADR 0119](decisions/0119-autofac-container-inline-in-application-start.md), session and request events: [ADR 0080](decisions/0080-request-events-and-session-as-middleware.md), `Application_Error`: [ADR 0116](decisions/0116-application-error-as-rethrowing-middleware.md) and [ADR 0090](decisions/0090-session-start-user-as-context-user.md), areas: [ADR 0086](decisions/0086-areas-to-map-area-controller-route.md), bundle orderers: [ADR 0087](decisions/0087-bundle-variables-and-identity-orderers.md), CDN bundles: [ADR 0111](decisions/0111-cdn-bundles-as-release-markup.md)), non-controller, ActionLink arguments, `web.config` → `appsettings.json`, configuration injection (and its package in libraries, [ADR 0156](decisions/0156-configuration-package-for-libraries.md); static code through a holder, [ADR 0165](decisions/0165-static-configuration-accessor.md)), `IHttpHandler` to endpoint classes ([ADR 0164](decisions/0164-ihttphandler-to-endpoint-class.md)), EF6 context configuration, view imports (and dropping an unread `@model HandleErrorInfo`, [ADR 0085](decisions/0085-error-view-handleerrorinfo-model.md)), async partials, boolean attributes written as C# in a tag ([ADR 0103](decisions/0103-conditional-boolean-attributes.md)), `@helper` to local functions and `@name` members in code blocks ([ADR 0160](decisions/0160-razor-helpers-and-code-block-verbatim-names.md)), a view's own `Request` ([ADR 0106](decisions/0106-view-request-members.md)), child actions to view components ([ADR 0107](decisions/0107-child-actions-to-view-components.md)), `Session` keys with a known int or string type ([ADR 0108](decisions/0108-session-typed-access.md); typed from reads, as JSON, and in static code: [ADR 0122](decisions/0122-session-types-from-reads.md)), per-request objects that read `HttpContext.Current` ([ADR 0110](decisions/0110-captured-httpcontext-for-per-request-objects.md)), `Server.MapPath` and the application root (paths read at run time and static helpers too, [ADR 0091](decisions/0091-mappath-run-time-paths-and-static-helpers.md); settings read by key: [ADR 0105](decisions/0105-server-machinename-and-mappath-settings.md); a root local split per folder: [ADR 0109](decisions/0109-application-root-split-per-folder.md)), usings of namespaces gone on .NET 10. `Program.cs` covers routes, area routes, filters, Web API routing, JSON casing, bundles, an Autofac container, session and the `BeginRequest`/`Session_Start` events; other events and error handling are noted. |
| **Recorder.Web** | `src/Quelvo.Recorder.Web` | An `IHttpModule` dropped into the **legacy** IIS app that captures request/response pairs (headers, body, status, timing, session/user context) and scrubs secrets/PII before writing. Targets .NET Framework (`net48`). | Method, URL, status, headers, timing, form and JSON request bodies, text response bodies, keyed session/user hashes; file sink, one JSON file per exchange ([ADR 0019](decisions/0019-recording-files-and-body-capture.md)). Runs under IIS Express in quelvo-corpus CI. Scrubbing policy of [ADR 0023](decisions/0023-recorder-scrubbing-policy.md): request inputs redacted unless allow-listed, secret names always redacted, PII patterns, redacted names listed in the recording |
| **Replay** | `src/Quelvo.Replay` | Loads recordings; restores the DB snapshot; replays each request against the legacy and migrated apps; stubs side effects (email, payments, outbound HTTP via WireMock.NET-style fakes); diffs responses + DB side effects; applies noise normalizers (timestamps, GUIDs, CSRF/antiforgery tokens, ordering, cookie names); classifies diffs as meaningful vs harmless. | Recording loader, interfaces, an HTTP replay runner ([ADR 0026](decisions/0026-http-replay-runner.md)), SQL Server snapshot state reset ([ADR 0027](decisions/0027-sql-server-snapshot-state-reset.md)), noise normalizers narrowed to values the run generated, with framework cookie renames paired and reordered JSON arrays reported once ([ADR 0058](decisions/0058-normalizer-hardening.md)), a diff engine for status, headers, JSON and text bodies, database state captured after each pass ([ADR 0028](decisions/0028-diff-engine.md)), and cookies per recorded session with fresh antiforgery tokens per target ([ADR 0030](decisions/0030-replay-session-continuity.md)), sign-in per target with test accounts from a sign-in file ([ADR 0038](decisions/0038-replay-sign-in-per-target.md)), and an HTTP stub and an SMTP stub from a stubs file, with each request's calls compared; a central sign-on ticket check is one HTTP route ([ADR 0053](decisions/0053-replay-side-effect-stubs.md)). Not yet run against a real app. |
| **Agent** | `src/Quelvo.Agent` | Orchestrator: plan the migration per project in dependency order; loop build → fix → test → replay; load recipes by detected pattern; call tools; escalate to a human when stuck or when a change is risky. LLM-provider-agnostic. | Interfaces, recipe loader, planning in dependency order (ADR 0073). The build → fix part of the loop, with deterministic fixers for restore errors, runs in `quelvo eval` (ADR 0146), then a test stage on a clean build (ADR 0147). No replay stage, LLM step or escalation yet. |
| **Llm.Anthropic** | `src/Quelvo.Llm.Anthropic` | `ILlmClient` implementations live outside Agent, one project per provider, so Agent stays provider-agnostic. | `AnthropicLlmClient`: Claude through the official Anthropic SDK, on the Claude API, Amazon Bedrock, Vertex AI or Microsoft Foundry; one request per call, refusals and cut-off replies thrown as `LlmIncompleteException` ([ADR 0128](decisions/0128-first-llm-client-anthropic-sdk.md), [ADR 0134](decisions/0134-llm-data-control.md)). |
| **Llm.OpenAI** | `src/Quelvo.Llm.OpenAI` | The same, for servers that speak OpenAI's chat completions API. | `OpenAICompatibleLlmClient`: Azure OpenAI or a local server (Ollama, vLLM, LM Studio) at an endpoint the customer names ([ADR 0134](decisions/0134-llm-data-control.md)). |
| **Decisions** (part of Agent) | `src/Quelvo.Agent` | Narrow typed judgments behind `IDecisionModel` (see below). | `LlmDecisionModel` stub |
| **Report** | `src/Quelvo.Report` | Generates the migration confidence report: endpoints covered, requests replayed, diffs found and how each was resolved, open items, test suites delivered. | Markdown report from one replay result ([ADR 0040](decisions/0040-report-from-one-replay-result.md)): verdict, coverage, open, accepted (by reason) and harmless differences, limits. No test suites yet, and fixes made in the migrated app are not shown. |
| **Cli** | `src/Quelvo.Cli` | `quelvo scan`, `quelvo migrate`, `quelvo replay`, `quelvo report`, `quelvo eval`. | `scan`, `replay` and `report` work; `migrate` runs the codemods (ADR 0048), with `--package Id=Version` for internal packages already ported (ADR 0102), and with `--build` the build → fix loop and the tests (ADR 0149); `eval` runs codemods, the build → fix loop and the tests per corpus entry (ADRs 0074, 0146, 0147) |
| **Evals** | `evals/Quelvo.Evals` | Runs the agent across the corpus; scores: builds? tests pass? replay diff clean? cost, steps. Groups failures. Detects regressions between runs. | Load manifest → run → score → write JSON. One runner: codemods then `dotnet build`, tests and replay listed as not run ([ADR 0074](decisions/0074-first-eval-runner-codemods-then-build.md)). Ten entries, a committed baseline, regressions by stage against it, and failure groups ([ADR 0082](decisions/0082-eval-baseline-regressions-by-stage.md)). An entry may consume a ported internal package, which the runner migrates and packs into its feed first ([ADR 0102](decisions/0102-ported-packages-as-new-versions.md)). |

Dependencies point inward: everything references Core; the CLI references everything. The recording file format
is defined once in `Quelvo.Recorder.Web/Format/` and compiled into both the recorder (`net48`) and Replay
(`net10.0`) ([ADR 0007](decisions/0007-shared-recording-format.md)).

### Scan rule IDs

`QV0xxx` project-level problems (unreadable project, reference cycle, COM references), `QV1xxx` package rules (`PackageAnalyzer.DefaultRules`),
`QV2xxx` code patterns (`LegacyPatternAnalyzer`: Roslyn syntax for C#, text for views; `ProjectSizeAnalyzer` for
large controllers; Web Forms markup and `ViewState`, ADR 0136), `QV3xxx` file patterns (`LegacyFileAnalyzer`, file
names only; file patterns ignore case on every OS), `QV4xxx` `Web.config`
structure (`WebConfigAnalyzer`: element names and counts, never values). The tables are hard-coded for now. A package rule can list several package IDs and yields one
finding per project.

The code-pattern analyzer handles three things real code does that a naive count misses: uses inside views, a
`using` alias for `System.Web.HttpContext`, and code inside `#if` blocks (each file is parsed once per symbol and
matches are de-duplicated by position). These were found by running the scanner over real apps (issue #12).

## Decision models

The agent delegates narrow, typed judgments instead of asking a general LLM open questions:

- "Is this diff meaningful?"
- "Which recipe applies to this file?"
- "What category is this build error?"
- "Is the agent looping?"
- "Safe to auto-commit?"

These sit behind the `IDecisionModel` interface (`DecisionKind` enumerates them).

- **Start with a regular LLM** (`LlmDecisionModel`).
- **Later, consider a calibrated decision model such as TypeSafe's Jev**: typed answers plus calibrated
  probabilities, 70–500 ms.
- Jev's precision has been criticized in independent tests, so **only swap it in where logs show a high-volume
  decision and evals confirm accuracy**.
- **Low confidence → human review.** The stub's confidence is a fixed, uncalibrated placeholder, so today
  everything goes to review.

## The improvement loop ("training" without training)

1. Corpus = synthetic look-alike apps + open-source legacy apps, each with known-good outcomes ([corpus.md](corpus.md)).
2. Run the agent across all of it; score every run.
3. Read failures and cluster them ("always breaks on Session", "loops on EF6 transactions").
4. Fix each cluster with the cheapest lever: **new codemod > better recipe > new tool > prompt tweak**.
5. Re-run everything; no regressions allowed. Repeat.

Fine-tuning is out of scope unless thousands of logged runs reveal a narrow high-volume task. Even then, try a
decision model first.

## Hard technical problems (expect these)

- **Replay determinism.** Timestamps, GUIDs, tokens, list ordering → normalizers.
  **State:** DB snapshot/restore per replay (SQL Server in Docker).
  **Side effects:** stub email, payments, outbound HTTP.
  Auth/session continuity across replayed requests.
- **Side effects and dependencies replay must stub or snapshot.** Planning listed email, payments and outbound
  HTTP. Profiling real apps (issue #12) added:
  - **Request-time calls to central services**, often made by a shared package on every request and often the
    source of each user's roles. The stub must give the legacy and migrated runs identical answers.
  - **Page layout fetched over HTTP at render time.** Unstubbed, the two sides differ whenever the remote layout changes.
  - **Generated documents:** PDFs and spreadsheets. A library upgrade changes the bytes, so these need a
    content-level comparison, not a byte diff. Replay compares xlsx by cell values (ADR 0070) and PDFs by their text
    in reading order (ADR 0071); other non-text bodies by hash (ADR 0069).
  - **Files written to local disk** (uploads, exports). Replay compares what each pass wrote in the folders given
    with `--legacy-files`/`--migrated-files` (ADR 0072).
  - **Several databases written in one request** with no transaction: snapshot and restore all of them together.
  - **Output caching:** disable it, or warm it identically on both sides.
  - **Cloud-tenant dependencies:** secrets from a key vault and token-based database sign-in need local stand-ins.
  - **External directories and multi-factor providers:** writes to a directory cannot be replayed against the real
    thing.
  - **Server-generated GUIDs and timestamps** in database rows as well as responses: normalize both diffs.
  - **Mail clients that pool connections.** .NET Framework's `SmtpClient` keeps idle connections, and a client
    that is never disposed (ELMAH's error mailer) leaves one open to the SMTP stub. `quelvo replay` stops its stubs
    after each run, so on the next run the app's first mail fails on the dead connection, and the failure looks like a
    difference. Restart the apps (touching `Web.config` is enough) between replay runs. Seen on the fat-controller app
    in `quelvo-corpus` ([ADR 0053](decisions/0053-replay-side-effect-stubs.md)); the cause is inferred from the
    symptoms, not traced.
- **Not every app is a good replay candidate.** Where the important effects are outside HTTP and the database
  (a directory, a third-party sign-in flow), replay proves little without stand-ins. Say so in the assessment.
- **Coverage is per role.** Apps that authorize with inline checks need recordings for each role and for anonymous
  access, or a lost check goes unnoticed.
- **Recording inputs safely.** Some APIs take inputs from custom headers; see
  [ADR 0010](decisions/0010-recorder-header-policy.md) for the redact-by-default policy.
- **Legacy code needs Windows** (.NET Framework runtime + IIS) → Windows containers/VMs, slow and clunky.
  CI needs Windows runners for anything that runs legacy apps.
- **Context limits** on large solutions → retrieval/chunking strategy, project-by-project plans.
- **Customer trust.** They won't upload source casually → design for running inside the customer's environment
  from the start (CLI, no mandatory cloud).

## Tech choices

- **.NET 10 SDK**, C#, pinned in `global.json` (10.0.2xx feature band, `rollForward: latestFeature`).
- `Directory.Build.props`: nullable, implicit usings, warnings as errors, latest language version, analyzers on.
- Central package management (`Directory.Packages.props`). Solution file: `Quelvo.slnx`.
- Tests: xUnit v3 + Shouldly on Microsoft.Testing.Platform ([ADR 0006](decisions/0006-test-stack.md)).
- CLI: `System.CommandLine`.
- Roslyn: `Microsoft.CodeAnalysis.CSharp` for the codemods; `Microsoft.CodeAnalysis.Workspaces.MSBuild` in the eval, to compile the projects behind a failed one ([ADR 0199](decisions/0199-eval-compiles-projects-behind-a-failed-one.md)).
- Recorder targets **`net48`**; consider multi-targeting `net462;net48` later for older apps. It builds on
  Linux/macOS via the `Microsoft.NETFramework.ReferenceAssemblies` package; running it needs Windows.
- LLM access goes through an interface (`ILlmClient`). API keys come from environment variables / user-secrets
  only, never committed. The first implementation is `AnthropicLlmClient` ([ADR 0128](decisions/0128-first-llm-client-anthropic-sdk.md)).

## CI

`.github/workflows/ci.yml`:

- `ubuntu-latest`: start SQL Server 2022 in Docker for the state-reset tests (ADR 0027), restore, build (warnings as errors), test, then `quelvo scan tests/fixtures --json` as a smoke test.
- `windows-latest`: build `Quelvo.Recorder.Web`; a placeholder step for future legacy-app replay runs.

## Repos

See [ADR 0001](decisions/0001-monorepo-plus-corpus.md): this monorepo (`quelvo`), a separate `quelvo-corpus`,
the public `quelvo-site` ([ADR 0049](decisions/0049-public-site-repo.md)), one private repo per client engagement,
and later a public `quelvo-replay`.
