# 0147: The eval tests a clean build with dotnet test, and tests pass only when at least one ran and none failed

Date: 2026-12-10

## Context

The agent loop's next stage after build → fix (ADR 0146) is test. The eval runner listed tests as not run on every
entry, and `TestsPassed` was always false.

Of the ten eval entries, only the synthetic static-context app has a test project (`Pinecrest.Bookings.Tests`, NUnit
2.6.4). ADR 0082 expects `testsPass` only for that app, but the manifest still expected it for eShop MVC as well. That
was left over from the first manifest (ADR 0074), and eShop MVC has no test projects in quelvo-corpus.

`dotnet test` (SDK 10.0.405) on the migrated static-context app exits 0 and runs nothing. The migrated test project
keeps `NUnit` 2.6.4 and has no test SDK or adapter, so no tests are found, and it writes no TRX file. Its exit code
proves nothing. On a project with the test SDK, NUnit 4 and its adapter, `--logger trx` wrote one TRX file whose
counters matched the run: 3 total, 2 executed, 1 passed, 1 failed, 1 not executed (skipped).

## Decision

- **Tests run only after a clean build.** For each solution at the top of the app folder, the runner runs
  `dotnet test --no-build --logger trx --results-directory <work>/test-results/<n>`, with the same environment as the build.
- **Counts come from the TRX files** (`TrxReader`), summed over the solutions. Executed excludes skipped tests. Failed
  counts errors, timeouts and aborts as well as failures, and the failed tests are named. The counts go in
  `RunResult.Tests`.
- **What the result says:**
  - **No TRX file:** no test ran. Tests stay in `NotRun` and `TestsPassed` stays false, whatever the exit code.
  - **Test projects found but nothing ran:** the failure reason says so. A test project here is one that references
    NUnit, xunit, MSTest or `Microsoft.NET.Test.Sdk`, or sets `IsTestProject`.
  - **Tests passed:** at least one test executed and none failed. Then only replay is left in `NotRun`.
  - **Tests failed:** `TestsPassed` is false, and the failure reason gives the count and up to five names.
- **The eval comparison gains a stage above a clean build: passing tests.** Two things count as a regression:
  - more failed tests than the baseline;
  - no tests running after a clean build when some ran before.

  Fewer failed tests is not a regression, but it isn't counted as better either: only reaching a higher stage is.

  Amended 2026-12-13 (owner's choice): failed tests are compared only when the baseline ran tests. An entry whose tests
  run for the first time has reached a later stage and counts as better, whatever fails; its failures are the new
  baseline. Bonobo Git Server's test project first built with 270 of 327 tests failing.
- **eShop MVC's `testsPass` expectation becomes false**, per ADR 0082's rule. Its result is unchanged: it still fails
  on replay.
- **No fixing of tests here.** Making static-context's NUnit 2 tests runnable is a separate step. It belongs in a
  codemod (test SDK and adapter, NUnit 2 → 3), the cheapest lever.

## Consequences

- **Ten-entry eval against the baseline: 0 regressions, 0 better, 0 new.** Five of ten still meet expectations.
  - Static-context now reports "1 test project(s), but dotnet test ran no tests (no test SDK or adapter it can run)".
  - The other eight built entries have no test projects and say nothing new.
  - The baseline is regenerated.
- The real test step returned 3 total, 2 executed, 1 passed and 1 failed on the scratch NUnit project, the same as
  its TRX file.
- Tests add one `dotnet test` per solution to every built entry, and one step per solution to entries whose tests ran.
- Replay is the last check not run.

## Date

2026-12-10
