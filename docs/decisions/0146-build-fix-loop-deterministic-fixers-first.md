# 0146: The agent loop starts as build → fix with deterministic fixers for restore errors, and no LLM

Date: 2026-12-10

## Context

Milestone 2 (#3) asks for an "Agent loop for mechanical changes: build → fix → test → replay, with tools and human
escalation". `Orchestrator.RunAsync` threw `NotImplementedException`. The eval runner (ADR 0074) ran the codemods and
one build.

On today's baseline, nine of the ten eval entries already build after the codemods. The tenth, the synthetic Web Forms
app, fails with 154 compile errors, because its pages need a Razor Pages rewrite (ADR 0012), which is not mechanical.
NuGet Gallery, which quelvo-corpus holds as a wide-tier app (ADR 0025), is not in the eval manifest. Run through the
eval runner on main (corpus commit `06b25cb`, .NET SDK 10.0.405), it fails at restore with 128 distinct errors:

| Code | Count | What it is |
| --- | --- | --- |
| NU1701 | 58 | a package built only for .NET Framework, restored for net10.0 |
| NU1605 | 42 | a package downgrade: a project pins a lower version than something it uses needs |
| NU1903, NU1902, NU1904 | 9, 2, 1 | a package version with a known vulnerability |
| NU1510 | 8 | a reference to a package the target framework already provides |
| NU1603 | 5 | a pinned version that does not exist; a higher one was resolved |
| NU1107 | 3 | a version conflict between two dependency chains |

Several of these are warnings that the app's own `TreatWarningsAsErrors` turns into errors. Old-style projects with
`packages.config` never ran these restore checks. Restore stops before compiling, so the compile errors behind them
can't be counted yet.

## Decision

- **The first part of the loop is build → fix, with no LLM.** `BuildFixLoop` in `Quelvo.Agent`:
  1. builds the app;
  2. passes the errors to deterministic fixers (`IBuildFixer`);
  3. writes their changes and builds again.

  It stops for one of four reasons: the build succeeds; no fixer changes anything; a round of fixes leaves the errors
  exactly as they were; or five rounds of fixes have run. Whatever is left stays in the result for a person. Nothing
  leaves the machine.
- **A fixer follows the codemod rules:** pure (project texts and errors in, changed texts out), idempotent, and it
  leaves formatting it doesn't need to touch. It exists only for errors that a build reveals and the source alone
  doesn't. A fix that the source alone can decide belongs in a codemod; that is still the cheapest lever.
- **Two fixers to start.** Each does what NuGet's own message asks:
  - `package-downgrade` (NU1605) raises every `PackageReference` pinned at exactly the low version to the version
    required. It skips a pin written as a range, as a `Version` element, or through central package management. It
    also skips a downgrade reported with more than one higher version.
  - `framework-provided-package` (NU1510) removes the reference from the project the error names.
- **Warnings are never silenced.** The loop refuses any change that alters how often `NoWarn`, `WarningsAsErrors`,
  `WarningsNotAsErrors`, `TreatWarningsAsErrors`, `MSBuildTreatWarningsAsErrors`, `NuGetAudit` or `WarningLevel`
  appear in a project file. A framework-only package or a known vulnerability is a finding for a person, or a
  package-swap codemod to write. It is never something to hide.
- **The eval runner uses the loop.** It runs the codemods, then the loop with the default fixers. `RunResult` gains
  `BuildFixes`, one line per change. Steps count one per changing codemod, one per solution on each build, and one per
  fix.
- **Builds stay solution-wide** (`DotnetBuilder`), not project by project in plan order. NuGet restores every project
  in one pass, so restore errors come out whole. Building project by project matters once compile errors are in play,
  where MSBuild skips a project whose reference failed. That comes with the compile fixers.
- **Not in this part:** the test and replay stages, an LLM step through `ILlmClient` (opt-in, never the default,
  ADR 0134), escalation through `IHumanEscalation`, and `quelvo migrate` running the loop. `Orchestrator.RunAsync`
  still throws, and its message now points here.

## Consequences

- **The ten-entry eval is unchanged:** 0 regressions, 0 better and 0 new against `evals/baselines/corpus.json`. Every
  field matches the baseline except the new, empty `buildFixes`.
- **NuGet Gallery, same runner and corpus commit, main against this change: 128 → 73 distinct errors.**
  - The loop made 15 fixes in 2 builds:
    - EntityFramework 6.4.0-preview3-19553-01 → 6.5.2 in 6 projects;
    - NuGet.Configuration 5.8.0-preview.3.6823 → 5.8.0 in 1 project;
    - 8 references the framework provides, removed from `NuGetGallery.csproj`.
  - All the NU1605, NU1510 and NU1107 errors are gone, and one NU1903 and one NU1902 went with the versions replaced.
  - Left: NU1701 ×58, NU1903 ×8, NU1603 ×5, NU1902 ×1, NU1904 ×1. All of these are for a person, or for package-swap
    codemods: the cheapest lever.
- **Why the EntityFramework downgrade happens at all:** EntityFramework needs 6.5.2 because the migration references
  `Microsoft.EntityFramework.SqlServer` 6.5.2. A codemod that raises EntityFramework along with it would fix this
  before the build. The fixer stays as the general case.
- **NuGet Gallery stays out of the eval manifest for now.** The NU190x findings come from vulnerability data on
  nuget.org, which changes without any change here, so the baseline would show regressions nobody made. Adding it
  belongs to the "Eval suite of 10 to 20 repos" line, with that settled first.
- **Removing a framework-provided reference** means the app gets the framework's version, usually a newer one. An API
  change between the two shows up as a compile error once restore passes.

## Date

2026-12-10
