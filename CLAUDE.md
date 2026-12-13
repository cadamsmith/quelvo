# CLAUDE.md

Rules for AI agents (and humans) working in this repo. Read [README.md](README.md) for what Quelvo is.

## Commands

```sh
dotnet build                                                  # must pass with zero warnings (warnings are errors)
dotnet test                                                   # xUnit v3 on Microsoft.Testing.Platform
dotnet run --project src/Quelvo.Cli -- scan tests/fixtures    # add --json for JSON
dotnet run --project src/Quelvo.Cli -- eval-dashboard          # evals/dashboard.html, the eval's history (ADR 0168)
cd site && npm ci && npm test                                 # the public site (site/README.md)
```

`git config core.hooksPath .githooks` (once per clone) refreshes the dashboard after each pull.

`dotnet test` uses the Microsoft.Testing.Platform runner (set in `global.json`), so pass a solution
with `--solution Quelvo.slnx`, not as a bare argument.

## What to work on

- Work state lives in this repo's GitHub issues, not in files ([docs/roadmap.md](docs/roadmap.md), [ADR 0009](docs/decisions/0009-state-in-github-issues.md)).
  The current milestone is Milestone 2, issue #9; Milestone 1 is done. Issue numbers in docs written before 2026-12-12
  refer to the private planning archive ([ADR 0219](docs/decisions/0219-open-source-fresh-repo.md)); the ones that moved
  are in [docs/issue-map.md](docs/issue-map.md).
- **Build only what an open milestone issue asks for.** If a task drifts into a `parked` issue, the "Later" issue (#11) or outside the scope
  below, stop and say so. The owner decides.
- When work finishes, tick the checklist item in the issue body and post a dated comment on the issue
  (`Status, YYYY-MM-DD: ...`). Notes go in comments, not the body ([ADR 0016](docs/decisions/0016-status-notes-as-issue-comments.md)).
- New ideas become issues labelled `proposed`, not code.

## Principles

- **Deterministic first, LLM second.** Mechanical changes (SDK-style csproj, namespaces, package swaps,
  `web.config` → `appsettings.json`) are Roslyn/XML codemods: fast, cheap, repeatable. The LLM handles judgment calls only.
- **The model isn't the product.** There is no model training or fine-tuning. The moat is the eval suite,
  the library of codemods and recipes, and the replay verification engine.
- **Everything measurable.** Every agent run is scored by the eval harness.
- **Vendor-neutral.** Verification must work on code migrated by anyone: Quelvo, Copilot, AWS, a freelancer, or by hand.
- **Never store or leak customer code or secrets.** Scrub secrets and PII at record time.

## Hard rules

- **Never commit customer code, external proprietary code, recordings, or secrets.** This repo is public. Code
  migrated for someone else never goes in `quelvo` or `quelvo-corpus`. `recordings/`, `*.har` and `.env` are git-ignored; keep it that way.
- **API keys** come from environment variables or user-secrets only. All LLM access goes through `ILlmClient`.
- **Fixtures are synthetic.** Everything under `tests/fixtures` is invented for this repo. No real connection strings or keys, even fake-looking ones copied from somewhere.
- **No fabricated stats.** In docs, reports, marketing copy and examples: every number must come from a real run.
  No invented testimonials, logos or benchmarks. Mark placeholders clearly as placeholders.
- **`local-analysis/` is local-only.** It is git-ignored and holds any proprietary apps studied for their shape, and their analysis output.
  Never copy anything from it into tracked files, issues, PRs or commit messages, never `git add -f` it, and never run
  `git clean -x` or `git clean -X` in this repo: that deletes it.
- **Legacy codebases from outside** (see [docs/corpus.md](docs/corpus.md)) may be used only for aggregate structural analysis. Never copy, migrate, or commit them.
- **Scope (M1):** ASP.NET MVC 5 (+ optional Web API 2, EF6) and ASP.NET Web Forms → ASP.NET Core on .NET 10. MVC goes first.
  No WCF or VB.NET work yet ([ADR 0004](docs/decisions/0004-mvc5-first-scope.md), [ADR 0011](docs/decisions/0011-webforms-in-milestone-1.md)),
  except WCF clients (calling SOAP services), which are in scope; hosting WCF services is not ([ADR 0174](docs/decisions/0174-wcf-clients-in-scope-servers-later.md)).
  Web Forms pages are rewritten to Razor Pages ([ADR 0012](docs/decisions/0012-webforms-to-razor-pages.md)).
  ASP.NET Dynamic Data is not migrated: it is kept out of the build and reported ([ADR 0224](docs/decisions/0224-dynamic-data-not-migrated.md)).

## Codemods

- Implement `ICodemod` in `src/Quelvo.Codemods`. A codemod is pure (text in, text out), **idempotent**
  (applying twice equals applying once), and preserves formatting it does not need to touch.
  A codemod that needs more than the file it rewrites implements `IProjectCodemod` instead: same rules, a snapshot of
  the project folder in, changed and deleted files out ([ADR 0017](docs/decisions/0017-project-codemods.md)).
- Every codemod has **before/after fixtures** in `tests/Quelvo.Codemods.Tests/Fixtures/<Name>/` and tests for:
  before → after, idempotency, and the inputs it must leave alone.
- When fixing an agent failure, use the cheapest lever: new codemod > better recipe > new tool > prompt tweak.

## Recipes

- One markdown file per pattern in `recipes/`, with exactly four `##` sections: **Detect**, **Steps**, **Gotchas**, **Verify**
  (see [recipes/README.md](recipes/README.md)).
- A placeholder is a title plus `TODO`. `tests/Quelvo.Agent.Tests/RecipeTests.cs` enforces the file list and sections; update it when adding a recipe.
- Source material: [docs/migration-knowledge.md](docs/migration-knowledge.md). Add what real migrations teach; never paste customer code.

## Evals

- Corpus apps live in the separate `quelvo-corpus` repo and are referenced from `evals/manifests/` by commit SHA.
  `corpus.example.json` shows the format (its all-zero SHAs are placeholders).
- `quelvo eval <manifest> --corpus <quelvo-corpus clone>` runs each entry through `CodemodBuildRunner` (codemods, then
  `dotnet build` through the build → fix loop's deterministic fixers, then `dotnet test` on a clean build; no LLM or replay
  yet, [ADR 0074](docs/decisions/0074-first-eval-runner-codemods-then-build.md), [ADR 0146](docs/decisions/0146-build-fix-loop-deterministic-fixers-first.md),
  [ADR 0147](docs/decisions/0147-test-stage-counts-only-tests-that-ran.md)),
  scores it against expected outcomes, and writes results JSON. `evals/manifests/corpus.json` is the real manifest.
- `evals/baselines/corpus.json` is today's result. Run with `--baseline evals/baselines/corpus.json` to check for
  regressions (exit 1 only on one, [ADR 0082](docs/decisions/0082-eval-baseline-regressions-by-stage.md)); when a change
  moves the results, regenerate it with `--results evals/baselines/corpus.json` in the same PR.
- Entries with `ported` packages pack them fresh each run ([ADR 0102](docs/decisions/0102-ported-packages-as-new-versions.md)).
  When building a migrated consumer by hand, set `NUGET_PACKAGES` to a scratch folder: a ported version in your global
  packages folder makes the eval fail those entries until it is deleted.
- The loop: run everything → cluster failures → fix with the cheapest lever → re-run everything. **No regressions allowed.**

## Decisions

- Write an ADR in `docs/decisions/` (`NNNN-short-title.md`, **Context / Decision / Consequences / Date**) only for a
  decision someone would otherwise re-argue or reverse: scope, architecture, a policy later work must follow (privacy,
  noise, what counts as passing), or a choice between real alternatives ([ADR 0220](docs/decisions/0220-fewer-adrs.md)).
  Next free number: 0233.
- Everything else goes in the commit message or PR description, or in the doc it belongs to: what a codemod now
  handles, package versions, corpus and eval additions, one-off fixes. When unsure, no ADR.
- If something is ambiguous, take the simplest interpretation, record the assumption, and move on.

## Code conventions

- .NET 10, C# latest, nullable enabled, implicit usings, file-scoped namespaces. Package versions only in `Directory.Packages.props`.
- Tests: xUnit v3 + Shouldly ([ADR 0006](docs/decisions/0006-test-stack.md)). Test projects get their packages from `tests/Directory.Build.props`.
- `src/Quelvo.Recorder.Web` targets `net48` and its `Format/` files are also compiled into `Quelvo.Replay`
  ([ADR 0007](docs/decisions/0007-shared-recording-format.md)): keep them to plain classes, no records or `init`.
- Stubs throw `NotImplementedException` with a pointer to the roadmap, or are named `NoOp*`/`NotImplemented*`. Don't make a stub look finished.
