# 0149: `quelvo migrate --build` runs the build → fix loop and the tests on the migrated folder

Date: 2026-12-10

## Context

The build → fix loop (ADR 0146) and the test stage (ADR 0147) ran only inside `quelvo eval`, on corpus entries.
`quelvo migrate` ran the codemods and stopped (ADR 0048). So a person migrating a real app got none of it: no restore
fixes, no build, no test run.

## Decision

- **`quelvo migrate --build`, after writing the codemods' changes:**
  1. runs `BuildFixLoop` with the default fixers on the folder, with `DotnetBuilder` building each solution at its top;
  2. if the build is clean, runs the tests the same way the eval does: `dotnet test --no-build --logger trx`, with
     counts from the TRX files.
- **Output:**
  - The text says whether the folder built and after how many builds, or why the loop stopped.
  - It lists every fix the loop made.
  - It groups the remaining errors by code, with three examples each.
  - It gives the test counts, or one of: no test projects, test projects that ran nothing, or no tests because the
    build failed.
  - `--json` writes all of it under `build`.
- **Exit code:** 0 only when the codemods ran cleanly, the folder built, and its tests passed. An app with no test
  projects counts as passing on that last point. A test project whose tests didn't run is not a pass, the same rule as
  ADR 0147.
- **What it refuses or leaves alone:**
  - `--build` can't be combined with `--dry-run`, because it builds what the codemods wrote. It refuses before changing
    anything.
  - TRX files go to a temporary folder outside the app and are deleted afterwards, so the user's folder gets no test
    output. Builds still leave the usual `bin` and `obj`.
  - The build uses the user's own NuGet settings and packages folder. The eval's scratch packages folder is for the
    eval only.
- **`DotnetBuilder`, `TrxReader` and the test-project check stay in `Quelvo.Evals`.** The CLI already references it.
  The test-project check moved to a shared `TestProjects` class so the eval and `migrate` agree on it.
- **Not in this step:** replay, the LLM step and escalation.

## Consequences

- **Run on fresh copies from quelvo-corpus `06b25cb` with SDK 10.0.405:**
  - **Synthetic static-context app:** built on the first build, 22 of 22 tests passed, exit 0.
  - **NuGet Gallery:** not built after 2 builds. The loop made the same 15 fixes as in the eval (ADR 0146) and left 73
    distinct errors (NU1701 ×58, NU1903 ×8, NU1603 ×5, NU1902 ×1, NU1904 ×1). Exit 1.
- `migrate` without `--build` is unchanged except for one output line, which now names the option.

## Date

2026-12-10
