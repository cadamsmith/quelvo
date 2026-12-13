# 0074: The first eval runner checks out an entry, runs the codemods and builds; tests and replay are listed as not run

Date: 2026-12-06

**Superseded in part by [0146](0146-build-fix-loop-deterministic-fixers-first.md):** the runner now builds through the
build → fix loop with deterministic fixers, not once.

## Context

Milestone 2 (#3) asks for an eval runner for one corpus entry, a `quelvo eval` command and real SHAs in a manifest.
The harness (`EvalHarness`) already loaded a manifest, ran each entry through an `IEvalRunner` and scored it, but no
runner existed, `quelvo eval` printed "not implemented yet", and the only manifest had all-zero placeholder SHAs.
The agent loop (build → fix → test → replay) and `ILlmClient` are not built, so a runner cannot drive an agent yet.
Without an eval, nobody can measure the codemods on a real app, and the agent loop would start with no baseline.

## Decision

- **`CodemodBuildRunner` is the runner: no agent, no LLM.** For one entry it:
  1. takes the entry's folder at its commit out of a local quelvo-corpus clone with `git archive`;
  2. runs every codemod over it, the same `SourceTree` → `CodemodPipeline.Default` → write steps as `quelvo migrate`,
     so eval and migrate cannot drift apart;
  3. runs `dotnet build` on each `.sln`/`.slnx` at the top of the folder: the whole solution, as a customer's would
     be built. There is no per-entry build target. Add one when an entry's solution holds projects that should not be
     scored.

  `CostUsd` is 0. `Steps` counts the codemods that changed something plus the solutions built. Codemod failures and
  files not written go into `FailureReason`, and the build still runs.
- **Taking the code out.** `--corpus` names a local clone. The runner never fetches, and it never touches the clone's
  working tree. A commit the clone does not have, a path missing at that commit, a path with `..`, a short SHA or the
  all-zero placeholder fails the entry with the reason, and no build runs.
- **Building outside this repo.** The work folder is under the system temp folder, so this repo's
  `Directory.Build.props` (warnings as errors), central package versions and `global.json` do not reach the app's
  build. The variables a parent `dotnet` sets (`MSBuildExtensionsPath`, `MSBuildSDKsPath`, `MSBUILD_EXE_PATH`) are
  removed, so a build started from `dotnet test` uses the right SDK. The folder is deleted after each entry. `--keep`
  keeps it.
- **"Not run" never counts as passed.** `RunResult` gets `NotRun` (here `tests`, `replay`) and `BuildErrors`. A check
  that did not run leaves its flag false. An entry that expects tests or replay to pass fails until the agent loop
  runs them.
- **Build errors are recorded, not just counted.** MSBuild's error lines are parsed into code, project, file, line and
  message. Paths are made relative to the app folder, so results do not carry the machine's temp path, and repeated
  lines are dropped. The count is a lower bound: MSBuild does not compile a project whose reference failed to build.
- **Manifest.** Entries get an optional `path`: the app's folder inside the repo, since one corpus folder holds
  several apps (eShopModernizing has the MVC and the Web Forms solutions). `repo` now names the repo
  (`quelvo-corpus`). `evals/manifests/corpus.json` is the real manifest. It has one entry, the eShopModernizing MVC
  solution at quelvo-corpus `692c504b89e16e5c924618fa020d59385c36eff4`.
- **Expectations are the target, not today's result.** The eShop entry expects builds, tests and a clean replay, and
  it fails until the tool gets there. Lowering an expectation to make a run pass is not allowed.
- **`quelvo eval <manifest> --corpus <clone> [--entry <name>] [--results <file>] [--keep]`** prints a table (met,
  built, errors, steps, not run, the reason) and exits 0 only when every entry met its expectations.

## Consequences

- The first real run (2026-12-06, macOS, .NET 10 SDK, about 3 s) shows eShop's MVC solution does not build after
  the codemods. There are 2 distinct errors, both `SYSLIB0011` (`BinaryFormatter` is obsolete) in
  `eShopLegacy.Utilities/Serializing.cs`, and 11 codemods changed files. With that warning suppressed by hand, the
  build reaches the next layer: 19 distinct errors, all in the legacy app `src/eShopLegacyMVC` (11 `CS0246` and
  8 `CS0234`, types and namespaces not found). So the 2 errors are a lower bound, as stated above.
- That solution also holds `eShopPorted`, upstream's own partial port (ASP.NET Core 2.2 on `net461`). The codemods
  change it too, and it is built and scored with the rest. None of the errors above are in it.
- The build runs MSBuild on corpus code, which can run that code's targets. The corpus is our own private repo, so
  this is accepted. Running a customer's code this way needs the container work in #3.
- Not done: tests and replay, failure grouping, regression detection between runs, and running in a container. The
  only build host is the developer's machine, and old-style projects the codemods do not convert fail there because
  they need .NET Framework.
- The "Eval suite of 10 to 20 repos" line can now add entries to `corpus.json`.
