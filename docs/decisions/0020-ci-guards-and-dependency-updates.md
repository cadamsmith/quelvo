# 0020: CI guards against leaks, and Dependabot updates only what may change

Date: 2026-11-25

## Context

The hard rules in [CLAUDE.md](../../CLAUDE.md) (no secrets, no recordings, nothing from `local-analysis/`) were
enforced only by `.gitignore`, which `git add -f` gets past. Both repos are private on a free GitHub plan, so GitHub
secret scanning and branch protection are not available. Dependencies were updated by hand. The owner asked for the
CI recommendations to be carried out.

## Decision

- **`quelvo` CI has a `leak-guard` job.** It fails if any tracked file matches `local-analysis/`, `recordings/`,
  `*.har` or `.env*` (except `.env.example`), and it runs gitleaks over the full history. The gitleaks binary is
  downloaded at a pinned version and checked against its published SHA-256. A gitleaks hit in a fixture is a real
  failure: fixtures must not contain fake-looking keys either.
- **Dependabot in `quelvo`** updates NuGet packages and GitHub Actions weekly, each ecosystem grouped into one PR.
- **Dependabot in `quelvo-corpus` updates GitHub Actions only.** The legacy apps must stay legacy, and the
  hand-migrated apps are a record of what a migration produced; package updates to either would change the corpus.
- **Superseded runs are cancelled** on pull requests in both repos; runs on `main` are never cancelled.
- **`quelvo-corpus` builds pull requests too**, with the same path filters as pushes to `main`.

## Consequences

- Nothing yet enforces "CI passed" before a merge: required status checks need branch protection, which private
  repos get only on a paid plan (GitHub Pro). Until the owner decides on that, whoever merges checks CI by hand.
- A grouped Dependabot PR fails as a whole if one update breaks the build; split it when that happens.
- `Quelvo.Recorder.Web` targets `net48`; a package update that drops `net48` support fails the Windows job and is
  declined.
