# 0031: CI skips build, test and the recorder build on pull requests that change only documentation

Date: 2026-11-26

**Superseded in part by [0145](0145-ci-minutes-budget.md):** pushes to `main` no longer run the Windows recorder build, and the recorder job also skips pull requests that do not touch it. The rest stands.

## Context

Every pull request runs the full CI ([ADR 0020](0020-ci-guards-and-dependency-updates.md)): the leak guard, build
and test on Ubuntu with SQL Server in Docker, and the net48 recorder build on Windows. A pull request that only changes
an ADR, a status note or the README waits for all of it, although none of it can fail because of such a change.

The `main` ruleset requires the checks "Build and test (ubuntu)" and "Recorder (windows)". A workflow-level `paths`
or `paths-ignore` filter would not run those jobs at all, and a required check that never reports blocks the merge.

## Decision

- A `changes` job lists the files a pull request changes (`base...head`). The build-test and recorder-windows jobs
  need it and run only when something besides documentation changed. A skipped job counts as passing for a required
  check, so docs-only pull requests can merge.
- **Documentation** is anything under `docs/`, and any `*.md` file outside `recipes/` and `tests/`. Recipes are
  code for this purpose: `RecipeTests` checks their file list and sections. Everything under `tests/` is code too.
  Anything else (sources, project files, workflows, `global.json`, fixtures) runs everything.
- **The leak guard always runs.** A secret pasted into a doc is still a leak.
- **Pushes to `main` always run everything**, so `main` is fully built and tested after every merge.

## Consequences

- Docs-only pull requests finish in about the time the leak guard takes.
- A doc that a test reads, outside `recipes/`, would slip through untested. Today no test reads one; a test that
  starts reading a doc must add its path to the filter in `ci.yml`.
- A pull request that changes the workflow itself always runs everything.
