# 0198: The replay regression suite is an xUnit project that runs quelvo replay once per saved pass

Date: 2026-12-12

## Context

Milestone 2 (#3) lists "Emit the replay regression suite as runnable tests", and the ongoing verification offer waits
for a suite that can be handed over ([ADR 0062](0062-replay-suite-not-promised-yet.md)). Since
[ADR 0197](0197-replay-against-saved-expected-results.md), `quelvo replay --expected <pass> --migrated <url>` compares
the migrated app alone against the legacy app's saved pass. What was missing is something a customer runs with
`dotnet test`.

ADR 0197 said "once per recorded session". A recording folder holds several browser sessions (`SessionKey`), but a pass
replays the whole folder in recording order: sessions interleave, the databases are reset once per pass, and their end
state, the files and the stub calls are compared for the whole pass. Splitting a pass by session would change the
request order and break those comparisons.

Only `Quelvo.Cli` (the tool) and `Quelvo.Recorder.Web` are packages ([ADR 0135](0135-cli-tool-and-recorder-packages.md));
`Quelvo.Replay` is not.

## Decision

- **One test per saved pass,** that is per recording folder and the legacy pass saved from it. This is how "recorded
  session" reads in the corpus (the smoke session is one folder). A failing test's message is quelvo's diff.
- **`quelvo replay-suite <folder> --recording <dir> --expected <pass>`** writes an xUnit v3 project to the folder and adds
  the pair to its `suite.json`. `--name` names the test (default: the recording folder's name); a test of the same name
  is replaced, so emitting twice equals emitting once. `--accept`, `--sign-in`, `--stubs` and `--migrated-files` are
  passed on as for `quelvo replay`. Paths are stored relative to the suite's folder; the recordings and passes are
  referenced, never copied into generated code.
- **The test code is the same for every suite;** only `suite.json` differs. Each test runs `quelvo replay --expected`
  as a process: exit 0 passes, 3 fails with the diff, anything else fails as a run that could not be done. It writes the
  full result to `results/<name>.json`, git-ignored.
- **The tests shell out to the tool, pinned.** The project has a `.config/dotnet-tools.json` that pins `Quelvo.Cli` at
  the version that wrote it, so `dotnet tool restore` gets the same quelvo. `QUELVO_COMMAND` can point at a
  `quelvo.dll` or an executable instead; quelvo's own test uses that, so it doesn't need a packed tool.
- **No secrets in the suite.** The migrated app's URL comes from `QUELVO_MIGRATED_URL`. Database connection strings come
  from environment variables the suite names (`--migrated-db-env SHOP_DB`); a value that isn't a variable name is
  refused. Sign-in passwords already come from variables (ADR 0038).
- **The suite is walled off from the repository it sits in:** an empty `Directory.Build.props`, a
  `Directory.Packages.props` that turns central package management off, and a `global.json` that picks the Microsoft
  Testing Platform runner, which `xunit.v3` uses here as in quelvo. `xunit.v3`'s version is pinned in the generated
  project; a test keeps it equal to quelvo's `Directory.Packages.props`.
- **The tests run one at a time, in `suite.json` order:** they all hit the same app and databases. xUnit's default
  orders test cases "unpredictably but stably", so the generated code sets `[assembly: Parallelization(Mode =
  ParallelMode.None)]` and `[TestCaseOrderer(typeof(UnorderedTestCaseOrderer))]`, which keeps the theory rows in the
  order `suite.json` lists them. A test with three entries checks both; without the orderer it fails.

## Consequences

- The suite can be handed over: with the recordings, the saved passes and the tool, a customer runs it after each
  deploy without the legacy app. This is what ADR 0062 waited for; whether to offer ongoing verification now is the
  owner's call (#3).
- The databases must start where the legacy app's did when each pass was saved (ADR 0197). The generated README says
  so; quelvo doesn't seed them. With two passes against the same databases, the second starts where the first left
  them, so passes saved in sequence replay in the same sequence.
- `suite.json` stores paths relative to the suite's folder: the suite is handed over with its recordings and passes,
  in the same layout.
- quelvo's test runs a generated suite with `dotnet test` against a synthetic app: it passes when the app matches the
  saved pass and fails with the diff when a response changes. The default path through `dotnet tool run quelvo` is
  not tested here, because it needs a published package.
- Not proven on a real app yet. Next: emit eShop MVC's suite in quelvo-corpus CI from the saved pass and run it against
  the hand-migrated app, as the `replay-expected` job does with `quelvo replay`.
