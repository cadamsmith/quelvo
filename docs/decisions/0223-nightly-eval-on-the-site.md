# 0223: The eval runs nightly in CI and the site's /evals page shows its progress live

Date: 2026-12-13

## Context

Quelvo is built in the open, and the owner wanted the site to show how far it gets on real apps while it is being
built. Until now the eval ran only on the owner's machine (ADR 0074, ADR 0082), and its history lived in the committed
baseline and the local dashboard (ADR 0168). The new repo's baseline has two versions; the private archive has about
95, from 7 December 2026.

## Decision

Decided by the owner (live from a nightly CI run, archive history imported, headline + per-app table + trend chart, a
new /evals page plus a homepage strip).

- **`.github/workflows/eval-nightly.yml`** runs the full eval on a macOS runner every night and publishes `progress.json` to the
  `eval-data` branch, force-pushed as one commit. Not `main`: the ruleset takes changes there only through pull
  requests. A run that writes no results, or where no entry reached its build, isn't published.
- **`quelvo eval-progress`** turns eval results into that file: per run, per entry, the stage reached (the same
  `EvalComparison.Stage` the dashboard uses), build errors, errors behind failed projects (ADR 0199) and whether the
  entry met expectations. Only numbers: no build messages, paths or commit subjects. Only the current manifest's
  entries are kept, so dropped apps don't distort the trend, and a run that changed nothing is not kept.
- **The archive's history is imported without commit hashes** (`--from-git --no-commits`): its commits aren't public,
  and its subjects could name private work. Only the numbers for today's 13 apps are kept.
- **The site** renders `site/src/data/eval-progress.json` at build time, then fetches the published file from
  raw.githubusercontent.com in the browser and renders it again with the same code (`site/src/lib/eval-progress.ts`).
  The page says when the numbers were produced, by what commit, and marks them stale after 48 hours without a nightly
  run.

## Consequences

- The site's numbers move without a deploy. The build-time copy is a fallback for visitors without JavaScript or when
  GitHub is unreachable; refresh it with `quelvo eval-progress` when it gets far behind.
- The nightly run is on macOS, like the committed baseline and local runs. A trial on Linux matched except where
  Linux's case-sensitive file system breaks a build: Umbraco 8 references `FileResources/blockingweb.config` and
  SmartStoreNET imports `.nuget/nuget.targets`, each cased differently on disk. Mixing platforms would put that on the
  chart as a step that isn't progress. Fixing those references is a migration gap of its own (an app deployed to Linux
  would hit it).
- Runner minutes: one macOS job a night (about 10 minutes on the Linux trial), free on a public repo.
- Replay is not in the nightly eval yet (ADR 0074); the corpus's own CI still replays the deep-tier apps.
