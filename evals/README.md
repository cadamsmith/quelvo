# Evals

Scores the agent across a corpus of legacy apps so every change is measured. See the improvement loop in
[docs/architecture.md](../docs/architecture.md) and the corpus in [docs/corpus.md](../docs/corpus.md).

- `Quelvo.Evals/`: the harness. Load manifest → run each entry (`IEvalRunner`) → score against expected
  outcomes → write results JSON. The one runner, `CodemodBuildRunner` ([ADR 0074](../docs/decisions/0074-first-eval-runner-codemods-then-build.md)),
  takes the entry's folder out of a local quelvo-corpus clone with `git archive`, runs every codemod as `quelvo migrate`
  does, and runs `dotnet build` on each solution at the top of the folder, in the temp folder. No agent and no LLM yet:
  tests and replay are listed as not run, and a check not run never counts as passed.

  ```sh
  dotnet run --project src/Quelvo.Cli -- eval evals/manifests/corpus.json --corpus ../quelvo-corpus \
    [--entry eshop-modernizing-mvc] [--results results.json] [--baseline evals/baselines/corpus.json] [--keep]
  ```

  Every run prints failure groups: the build errors more than one entry shares. With `--baseline`, it compares each
  entry with an earlier results file and exits 1 only for a regression: an entry that gets less far (setup, restore,
  compile, built), new codemod failures or unwritten files, or a missing entry. Compile errors that change at the
  same stage are listed as a delta, not failed: counts are lower bounds ([ADR 0082](../docs/decisions/0082-eval-baseline-regressions-by-stage.md)).
- `Quelvo.Evals/WideTierCheck.cs` and `Quelvo.Evals.WideTier/`: the wide-tier check ([ADR 0025](../docs/decisions/0025-wide-tier-corpus-check.md)).
  It runs `quelvo scan` on an app, then every codemod, alone and chained, and fails if one throws or changes its own
  output. It never builds or runs the app and never writes to it. quelvo-corpus CI runs it on NuGet Gallery:

  ```sh
  dotnet run --project evals/Quelvo.Evals.WideTier -- <app folder> [--json <results file>]
  ```
- `manifests/corpus.json`: the real manifest. Expected outcomes are the target, not today's result.
- `manifests/corpus.example.json`: the manifest format. Each entry has `name`, `repo` (`quelvo-corpus`), `path` (the
  app's folder in that repo), `commit` (full SHA), `shapes` (tags) and `expected` outcomes (`builds`, `testsPass`,
  `replayClean`). An optional `support` list names files and folders outside the app's folder that its build needs,
  such as a parent `nuget.config` and its local feed: they are checked out at their repo paths, and codemods never see
  them ([ADR 0084](../docs/decisions/0084-eval-support-paths-and-committed-platform-package.md)). The all-zero SHAs in the example are placeholders.

Scores to track per run: builds? tests pass? replay diff clean? cost, steps.

Corpus code never lives in this repo; only manifests do. Results files are run output: don't commit them
unless they are a deliberate baseline. `baselines/corpus.json` is one: today's results for `manifests/corpus.json`.
Regenerate it when a change moves the results, in the same PR:

```sh
dotnet run --project src/Quelvo.Cli -- eval evals/manifests/corpus.json --corpus ../quelvo-corpus --results evals/baselines/corpus.json
```

## Dashboard

`quelvo eval-dashboard` writes `evals/dashboard.html` ([ADR 0168](../docs/decisions/0168-eval-dashboard.md)): every
committed version of `baselines/corpus.json`, read from git, as one page that loads nothing. It shows how far each entry
gets per version, error counts beside that, the codes and shared failures now, and a log of what each version moved.
`quelvo eval` refreshes it after a full run, with that run drawn as "not committed". `.githooks/post-merge` refreshes it
after a pull once a clone opts in with `git config core.hooksPath .githooks`. The page is gitignored.

## Nightly, on the site

`.github/workflows/eval-nightly.yml` runs the eval every night and publishes `progress.json` to the `eval-data` branch;
<https://quelvo.dev/evals/> draws it ([ADR 0223](../docs/decisions/0223-nightly-eval-on-the-site.md)).
`quelvo eval-progress` writes that file: numbers only, for the current manifest's entries. The site's build-time copy is
`site/src/data/eval-progress.json`; to refresh it from the published file:

```sh
curl -sL https://raw.githubusercontent.com/cadamsmith/quelvo/eval-data/progress.json -o site/src/data/eval-progress.json
```
