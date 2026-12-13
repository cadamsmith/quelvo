# 0082: Ten eval entries, a committed baseline, regressions by how far an entry gets, and failure groups

Date: 2026-12-07

## Context

`evals/manifests/corpus.json` had one entry, eShop MVC, so the "no regressions" rule (CLAUDE.md, Evals) was measured
on one app. After ADR 0081, eShop has no mechanical errors left. The shapes the codemods do not cover yet (inline
Autofac containers, `Application_Error`, `<globalization>`) live in the synthetic apps in quelvo-corpus, which were
checked only by the wide tier: idempotency, never a build.

Every entry's expected outcome is a target (ADR 0074), and no entry meets its target today, so `quelvo eval` always
exits 1: the exit code says nothing about whether a change made things worse. The milestone line asks for failure
grouping and regression detection between runs.

Error counts are lower bounds. A restore failure hides every compile error, a project that fails hides the projects
that depend on it, and an unresolved namespace hides the errors in code that uses it. In this repo's own history,
ADR 0081 took eShop from two using errors to errors that had been hidden behind them.

## Decision

- **Nine synthetic entries**, all at the corpus commit eShop is pinned to: `platform-module`, `read-only-api`,
  `fat-controller-app`, `static-context-app`, `webforms-app` and the four `template-family` apps. Targets follow
  each app's README:
  - `builds` everywhere.
  - `testsPass` only for `static-context-app`, the one app with tests.
  - `replayClean` for the four apps that are run, not for `platform-module` (a library) or `template-family`
    (never run).
- **A committed baseline**, `evals/baselines/corpus.json`: the results file of a run of the real manifest, today's
  result, not a target. Build errors are sorted (project, file, line, code, message) so a re-run writes the same file.
  A test checks that it has one result per manifest entry, in order, with no rooted paths.
- **`quelvo eval --baseline <results.json>`** compares each entry with the baseline.
  - **Stages.** An entry reaches setup, restore (an `NU` error), compile or a clean build.
  - **What counts as a regression:**
    - reaching an earlier stage than in the baseline;
    - more codemod failures than in the baseline;
    - more files left unwritten than in the baseline;
    - an entry in the baseline that is missing from the run.
  - **Not a regression:** a change in compile errors at the same stage. It is printed as a delta: gone errors with
    `-`, new ones with `+`. Errors are keyed by code, file and message, without the line, because codemods shift
    lines.
  - **Better:** a later stage, or the same stage with errors gone and none added.
  - **New:** an entry that is not in the baseline.
  - **Exit code.** With `--baseline`, the exit code is 1 only for a regression or bad input.
- **Failure groups**: every run prints the build errors that more than one entry shares (same code, same message),
  most entries first, top ten.
- **Updating the baseline** is a deliberate change: re-run with `--results evals/baselines/corpus.json` in the same PR as
  the change that moved it, so the diff shows what changed.

## Consequences

- Today's baseline: no entry builds.
  - eShop: 1 error.
  - `fat-controller-app`, `fenwick-assets` and `fenwick-permits`: 1 error each, `NU1101` for `Tidewater.Platform`.
    The package comes from a feed that `synthetic/pack-platform.ps1` fills on Windows and that is not committed, so
    restore fails and hides every compile error.
  - `platform-module` and `read-only-api`: 9 errors each.
  - `static-context-app`: 41.
  - `webforms-app`: 155 (Web Forms has no codemod yet).
  - `fenwick-training`: 12. `fenwick-visitors`: 7.
- The groups point at the next work: `HttpApplication` left in 4 entries, and the `System.Web.Mvc`,
  `System.Web.Optimization` and `Autofac.Integration` usings, `BundleCollection` and the `Tidewater.Platform` package
  in 3 each.
- Ten entries come from one repo, and four of them are stamped from one starter. The milestone line asks for 10 to 20
  repos, so it stays open.
- The private-feed entries say little until the feed problem is solved, for example by a package built for the eval
  or a stand-in the runner provides. That is a separate decision.
- A fix that makes a stage fail earlier is caught. A fix that makes compile errors worse at the same stage is only
  shown in the delta: a person reads it.
- Update, 2026-12-07: the three `NU1101` entries restore now: the package is committed to quelvo-corpus and entries can
  check out a parent `nuget.config` and its feed ([ADR 0084](0084-eval-support-paths-and-committed-platform-package.md)).
