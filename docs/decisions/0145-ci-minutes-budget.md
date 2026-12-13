# 0145: CI uses fewer Actions minutes: no repeat runs after a merge, fewer short jobs, Windows only when needed

Date: 2026-12-10

Decided by the owner.

## Context

quelvo and quelvo-corpus are private, so their Actions minutes count against the account's allowance (3,000 a month on
GitHub Pro). Windows minutes cost about 1.7 times as much as Linux ones. The December allowance ran out on the 10th:
by then quelvo-corpus had used about 59% of it (most of that on Windows in `build-legacy.yml`) and quelvo about 39%.
The per-job timings of the December runs showed three causes:

- **Every change ran twice.** A pull request ran CI, then the merge ran it again on `main`: 97 of quelvo's 207 CI runs,
  and 365 Windows minutes of quelvo-corpus's `build-legacy.yml`.
- **Short jobs are billed a full minute each.** quelvo's "Detect docs-only changes" and "No secrets or local-only
  files" took seconds but cost 211 minutes each. quelvo-corpus's `wide-tier.yml` ran 12 matrix jobs of well under a
  minute: 243 minutes.
- **The Windows recorder build ran on every code change** (204 Windows minutes) although it builds one project that
  most changes do not touch.

The `main` ruleset requires "Build and test (ubuntu)" and "Recorder (windows)", but not that a pull request is up to
date with `main`. `release.yml` relies on CI having built and tested the tagged commit on `main`.

## Decision

- **quelvo `ci.yml`:**
  - The docs-only check ([ADR 0031](0031-ci-skips-docs-only-pull-requests.md)) and the leak guard
    ([ADR 0020](0020-ci-guards-and-dependency-updates.md)) are one job, named "No secrets or local-only files". The
    diff step runs first, so build and test still run when only the leak guard fails, as before.
  - **"Recorder (windows)" runs only on pull requests that touch `src/Quelvo.Recorder.Web/`** or what every build
    shares (`Directory.Build.props`, `Directory.Packages.props`, `global.json`, a NuGet config, `ci.yml`). Otherwise
    it reports "skipped", which satisfies the required check. The Linux build already compiles and packs the recorder.
  - **Pushes to `main` run the leak guard and "Build and test (ubuntu)" only**, not the Windows recorder build. `main`
    stays built and tested after every merge, for `release.yml` and because pull requests need not be up to date.
- **quelvo-corpus `build-legacy.yml` and `wide-tier.yml` run on pull requests and by hand (`workflow_dispatch`), not
  on pushes to `main`.** Their path filters are unchanged.
- **quelvo-corpus `wide-tier.yml` runs every app in one job**, one after another, building the check once. The check
  works in memory and never changes the app folder. Every app runs even after one fails, and the step fails at the
  end naming each app that failed. The results are one `wide-tier` artifact with a JSON file per app.

## Consequences

- Estimated from the December 1-10 job timings (each job's run time rounded up to a minute): 285 Linux and 466
  Windows minutes would not have run, about $6.40 of the $18.35 used. The recorder gate saves up to 103 more Windows
  minutes and the single wide-tier job roughly 100 Linux ones, depending on what each pull request touches: 35-44% in
  all. At December's pace (about $58 a month) that is still over the allowance; grouping the `build-legacy.yml` jobs
  is the next step.
- A docs-only pull request costs one billed minute, not two.
- quelvo-corpus `main` is not re-checked after a merge. Two pull requests that pass alone but break together are
  caught only by the next pull request's run or a manual run from the Actions tab. quelvo `main` is still checked.
- A change outside the recorder's project that breaks its net48 build on Windows only, not on Linux, would be caught
  later, by the next pull request that touches the recorder. The Linux build makes this unlikely.
- A wide-tier failure shows as one failed check, not as a failed matrix entry: the log and the `::error::`
  annotations name the app.
- The `build-legacy.yml` jobs are still about 22 separate Windows jobs per run. Grouping them is the next lever.
