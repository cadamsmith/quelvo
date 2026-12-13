# 0195: quelvo's CI replays eShop MVC from quelvo-corpus with the pull request's own quelvo; legacy-app replays otherwise stay in the corpus

Date: 2026-12-12

## Context

Milestone 2 (#3) lists "Windows CI job that runs a legacy app and a replay (replaces the placeholder step in
`ci.yml`)". Since that line was written, quelvo-corpus's `build-legacy` workflow has come to run the legacy apps on
Windows (IIS Express and LocalDB, ADR 0013) and to replay six recordings against them. quelvo's `ci.yml` kept only a
step that printed "TODO".

The corpus pins quelvo per job, so its replays prove the quelvo they pin, not quelvo's main. A quelvo change can break
a corpus replay without anyone noticing until that job's pin moves. ADR 0194's error-page rule did exactly that to an
eShop MVC accept rule, and it was caught only by re-scoring the run by hand.

The owner also weighed moving the MIT and invented apps into quelvo, which would have meant one repository for the
replay checks. They chose to keep two repositories: the corpus holds other people's code under GPL-3.0, MS-RL and
Apache-2.0, and keeping it out of the product's repository keeps the product's licence clean.

## Decision

Decided by the owner on 2026-12-12.

- **The legacy-app replays stay in quelvo-corpus,** next to the apps. The placeholder step leaves quelvo's
  `recorder-windows` job. The job and its required check name, "Recorder (windows)", stay.
- **quelvo's CI runs one corpus replay against the pull request's own code.** It runs the `corpus-replay` job,
  "eShop MVC replay (corpus, windows)", on a pull request that changes the recorder, replay, the CLI, the report, core,
  the shared build settings or `ci.yml`.
  - The job runs quelvo-corpus's `eShopModernizing/smoke/mvc/record-and-replay.ps1`. That script builds and publishes
    the legacy app, records the smoke session with the pull request's recorder, checks the recording, publishes the
    hand-migrated app, and replays with the pull request's quelvo.
  - The job fails when that replay isn't clean.
- **The corpus is read at `main`, not pinned,** the reverse of how the corpus pins quelvo. Access is through a GitHub
  App, decided by the owner over a personal token. The app can read the contents of quelvo-corpus and nothing else; its
  id is the variable `CORPUS_APP_ID` and its key the secret `CORPUS_APP_PRIVATE_KEY`. The job mints a short-lived
  token on each run.
- **The job is skipped, not failed,** until the app is set up, and on Dependabot's pull requests, which get no secrets.
  It isn't one of the ruleset's required checks. Making it one is the owner's call.
- The checklist line is ticked once the job has passed on a real pull request.

## Consequences

- A quelvo change that breaks the eShop MVC replay is caught before it merges.
- **A quelvo change that means to move that replay's results** needs its corpus change, such as an accept rule,
  merged first. Otherwise this job fails, which is the point.
- The job costs about 15 to 20 Windows minutes per pull request that touches the paths above. Windows minutes are
  billed at twice the Linux rate on a private repository.
- Only eShop MVC is checked from quelvo. The other five corpus replays still prove only their pinned quelvo. Adding
  eShop Web Forms is the obvious next one, if a change ever gets past this check.
- Two places build eShop MVC: `build-legacy.yml` and the script. They share `run-smoke.ps1`, `replay.ps1`,
  `check-recording.cs` and the allow-list, so they differ only in the steps around those.
