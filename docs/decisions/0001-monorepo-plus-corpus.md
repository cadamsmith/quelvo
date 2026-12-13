# 0001: Product monorepo plus a separate corpus repo

Date: 2026-11-24

## Context

Quelvo has several kinds of code with very different sensitivity and licensing: the product, forks of open-source
legacy apps (some GPL), synthetic test apps, client code, a marketing site, and a replay engine that may be
open-sourced.

## Decision

- **`quelvo`** (private): the product monorepo. All components, evals harness, recipes and docs live here.
- **`quelvo-corpus`** (private for now): forks of open-source legacy apps and synthetic look-alike apps.
  Referenced from `evals/manifests/` by commit SHA.
- Later: **`quelvo-site`** (landing page), **one private repo per client engagement**, and a public
  **`quelvo-replay`** once its API is stable.
- **Never put client code in `quelvo` or `quelvo-corpus`.**
- Repos may start under the owner's personal GitHub account and be transferred to a `quelvo` org before clients
  or CI depend on them.

## Consequences

- The product repo stays free of third-party licenses and of anything confidential.
- Evals need a checkout step for the corpus, pinned by SHA, which keeps runs reproducible.
- Licenses must be checked before publishing any migrated fork (GPL forks stay GPL).
- Extracting `quelvo-replay` later means Replay must not depend on agent or business code. Today it depends only on Core.
