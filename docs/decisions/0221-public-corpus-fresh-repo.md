# 0221: quelvo-corpus is public too, from a fresh repo; both repos read each other without tokens

Date: 2026-12-13

## Context

[ADR 0219](0219-open-source-fresh-repo.md) opened quelvo and kept `quelvo-corpus` private, so nobody else could run
the eval. The owner decided to open the corpus as well. An audit of the private corpus found its imported apps each
keep their upstream licence and `UPSTREAM.md`, no secrets or proprietary code in the files written for it, and two
synthetic files and one `UPSTREAM.md` that quoted the profile of the legacy apps studied for their shape. Its history
carried the owner's personal email and the since-removed UC Davis apps (MIT themselves).

Each repo pins the other by commit SHA: quelvo's `evals/manifests/` pin corpus commits, and the corpus workflows pin
quelvo commits. Neither repo's old SHAs exist in the fresh repos.

## Decision

- **A fresh public `quelvo-corpus`**, like quelvo: one commit (`3bce1ed`) built from the private corpus's own tree
  objects (its YAFNET folders differ only by case, which a macOS checkout can't hold), with the scrubbed files
  replaced. The private repo stays as `quelvo-corpus-archive`.
- **Licences:** imported apps keep their upstream licences; the synthetic apps, scripts and workflows are MIT.
- **Every manifest entry is re-pinned to `3bce1ed`.** Every entry's folder there has the same git tree as at its
  old pin, except `synthetic/fat-controller-app` and `synthetic/static-context-app`, which gained only replay scripts,
  an accept file and README lines that the eval's codemod and build stages don't read. The baseline is unchanged.
- **The corpus workflows check out quelvo at `762d335` without a token**, and quelvo's `corpus-replay` job reads the
  corpus without the GitHub App. Jobs that pinned an older quelvo on purpose move with the rest; the corpus CI shows
  whether any of them relied on the older behaviour.

## Consequences

- Anyone can clone both repos and run `quelvo eval evals/manifests/corpus.json --corpus <clone>`.
- Actions minutes are free on public repos, Windows runners included, which eases the CI budget work (ADR 0145).
- `CORPUS_APP_ID`, `CORPUS_APP_PRIVATE_KEY` and `QUELVO_READ_TOKEN` are no longer used and can be deleted.
- Corpus issue and PR numbers before 2026-12-13 refer to `quelvo-corpus-archive`.
