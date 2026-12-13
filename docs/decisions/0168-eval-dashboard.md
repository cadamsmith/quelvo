# 0168: An eval dashboard, drawn from the baseline's git history

Date: 2026-12-10

## Context

The owner asked for a page to watch the eval results improve. It is not on Milestone 2's checklist (#3); the owner
asked for it directly. They chose the shape in a round of questions: a local file in this repo (not a hosted page), a
`quelvo` command in C# with tests, the generated page gitignored, and refreshed by `quelvo eval` and by a git hook.

The history already exists. Every change that moved the results regenerated `evals/baselines/corpus.json` in the same
PR (CLAUDE.md, ADR 0082): 62 committed versions on 2026-12-10, from the first baseline on 2026-12-07.

Error counts alone mislead. They are lower bounds (ADR 0082): fixing one layer shows the errors it hid, as when
BlogEngine went from 4 errors to 307 once a directive error stopped hiding them (ADR 0163). The page has to lead with
how far each entry gets, and show counts beside that.

## Decision

- **`EvalHistory`** (Quelvo.Evals) reads every commit that changed the baseline (`git log`, then `git show` for each),
  oldest first. A version that no longer parses is skipped and listed. A run not committed yet can be added on top.
- **`EvalDashboard`** renders one self-contained HTML page, with inline style, data and script, that loads nothing,
  as the confidence report does (ADR 0068). The data is condensed per version and entry: the stage
  (`EvalComparison.Stage`), distinct errors, met, built, tests and the top error codes. Full detail is kept for the
  latest version only, so 62 versions come to about 120 KB. Names and messages reach the page through `textContent`.
  The JSON is serialized with `<` escaped, so it can't close its script element. The page shows:
  - KPI tiles: entries meeting expectations, entries that build, real apps past restore, entries with passing tests,
    and distinct build errors. Each has its change since the last version and since the first, and a sparkline;
  - entries by stage per version (stacked columns), and stage per entry per version (a heatmap);
  - distinct errors per version for real and synthetic apps, with the lower-bound caveat on the chart;
  - a card per entry: stage now, errors over its own versions, when it was added and at what, and its top codes, or
    the same as a sortable table;
  - errors now by code, and the errors shared by more than one entry;
  - a log of every version, newest first, with what moved for each entry and regressions marked.
- **Colors** are the dataviz skill's reference palette. Stages use one blue ordinal ramp, checked with its validator
  (`--ordinal`) in light and dark. The dark ramp was widened after a render showed "clean build" and "tests pass"
  too close. Dark mode follows the OS, with a toggle.
- **`quelvo eval-dashboard`** writes `evals/dashboard.html` (`--baseline`, `--manifest`, `--working`, `--out`).
  The page is gitignored.
- **Refresh:**
  - `quelvo eval`, after a run of the whole manifest, rewrites the page with the run on top as "not committed". It
    skips that when the run equals the latest commit. A failure there is a warning; the eval's exit code doesn't
    depend on it. Tests call `RunAsync` without it, so they never write into the repo.
  - `.githooks/post-merge` rewrites it in the background after a pull or merge. It needs a one-time opt-in per
    clone: `git config core.hooksPath .githooks`.

## Consequences

- The page shows every change since the eval began, without anything new being stored. Its history is git's.
- A run on one entry (`--entry`) doesn't refresh the page: its totals would read as the whole corpus.
- The hook runs `dotnet run`, which builds the CLI first, so the page lags a pull by about as long as a build.
