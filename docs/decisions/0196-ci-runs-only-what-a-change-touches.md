# 0196: CI runs only what a change touches: corpus apps per pull request, quelvo's corpus replay on recorder and replay changes

Date: 2026-12-12

Decided by the owner.

## Context

[ADR 0145](0145-ci-minutes-budget.md) cut repeat runs and short jobs, but the December bill was still mostly
Windows minutes. Most of them came from quelvo-corpus's `build-legacy.yml`.

- **Every corpus pull request ran every app.** Any change under `eShopModernizing/` or `synthetic/` ran all 21
  Windows jobs. Run 48954286964 took 51 job-minutes, billed as 63 because each job rounds up to a whole minute. A
  pull request that changed one template-family app still paid for both eShop replays.
- **quelvo's "eShop MVC replay (corpus, windows)"** ([ADR 0195](0195-corpus-replay-check-in-quelvo-ci.md)) took about
  6 Windows minutes. It ran on any change to the recorder, replay, the CLI, the report or core, so it was also the
  slowest check on most pull requests.
- In quelvo's "Build and test (ubuntu)", about 45 of its roughly 150 seconds were spent waiting on two things: 27s
  pulling the SQL Server image before anything else could start, and 19s restoring NuGet packages with no cache.

The corpus doesn't follow quelvo's `main`. Each job checks out quelvo at a pinned commit written in
`build-legacy.yml`, so new quelvo code reaches corpus CI only when a pin moves, and moving a pin edits the workflow.

## Decision

- **quelvo-corpus `build-legacy.yml` runs only the apps a pull request touches, with the jobs that use them.**
  - A Linux `select` job reads the pull request's changed files and maps them to groups in
    `.github/select-legacy-jobs.py`. A group is one app plus its migrated copy, smoke folder and replay jobs.
  - The build matrix moved to `.github/legacy-apps.yml`, one entry per app with its group, and is filtered there.
  - Some groups bring in others. `synthetic/platform-module/` and `pack-platform.ps1` bring in the apps built against
    Tidewater.Platform: fat-controller, template permits and assets. `smoke/mvc/compare.ps1` brings in both eShop groups.
  - **Anything shared runs everything:** a path under the watched folders that belongs to no group, such as
    `synthetic/run-smoke.ps1` or `nuget.config`. So does the workflow itself, which covers every quelvo pin bump, and
    so do `legacy-apps.yml`, the selector and a manual run. Markdown is ignored, as in the paths filter.
  - The owner chose this over a weekly scheduled full run (about 260 Windows minutes a month) or a `full-ci` label.
    The gap that leaves is a `windows-latest` image change, which shows up at the next full run.
- **The two compare jobs are steps in the replay jobs.** They took about 30 seconds each and were billed a whole
  Windows minute each. They run after the replay, even when it fails, so neither result hides the other.
- **Corpus artifacts are kept for 7 days**, not 90. The platform package artifact is fetched by hand soon after the
  run that built it (ADR 0084), so 7 days is enough.
- **quelvo's corpus replay job runs on changes to `src/Quelvo.Recorder.Web/` and `src/Quelvo.Replay/`**, the build
  settings and `ci.yml`. It no longer runs for the CLI, the report or core. Replay was the most-changed of those
  folders in the past month (36 commits) and stays in.
- **quelvo's build-test pulls SQL Server in the background** while .NET sets up, restores and builds. It also caches
  `~/.nuget/packages`, keyed on `global.json`, the props files and every csproj. The cache is saved right after
  restore, never at the end of the job: by then the folder also holds the Quelvo.Cli tool the job installed and any
  ported packages the tests packed, and caching those could let a later run test an old build.
- Not done: merging the four template-family jobs into one. Once apps are selected per pull request, a change to one
  template would then build all four, so it would cost more on the pull requests that touch them.

## Consequences

- A corpus pull request that touches one app costs that app's jobs: about 1 to 2 Windows minutes for a template, about
  15 for an eShop app with its replay. Pin bumps and shared-script changes still cost a full run, about 60.
- **A missing edge in the group map can let a break through** until the next full run. If an app starts depending on
  another app's folder, add that to `GROUP_PATHS` or `BRINGS_IN` in the selector. The `select` job's log names each
  path and the groups it chose.
- A CLI, report or core change that breaks the eShop MVC replay is caught in quelvo-corpus when its pin moves, not on
  the quelvo pull request. Replay itself still references core, so a core change can still break it.
- The first NuGet cache entry is written by the first run after a dependency change. Until then that run restores
  from nuget.org, as before.
