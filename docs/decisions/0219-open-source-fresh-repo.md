# 0219: Quelvo is open source under MIT, in a fresh public repo that also holds the site

Date: 2026-12-12

## Context

Quelvo was planned as a product-enabled consulting service: fixed-price migrations sold with Quelvo's own tooling,
with selling to start after Milestone 2. The owner has a full-time job and limited hours, and decided that chasing
consulting work alongside it costs more than it returns. Open source keeps what the work is worth as public signal
and drops the sales, contracts and delivery work.

The private repo held more than code: its history, its issues (planning, the profile of the legacy apps studied for
their shape, business setup), draft client agreements and pricing. Flipping it to public would publish all of that.

## Decision

- **Licence: MIT**, for the code in this repo, the site's code included. The site's copy keeps its own terms
  ([site/CONTENT-LICENSE.md](../../site/CONTENT-LICENSE.md)).
- **A fresh public repo** starts from a scrubbed copy of the private repo's tree at 2026-12-12, with one initial
  commit. The private repo stays as an archive, with its history and issues.
- **Removed:** the business plan, pricing, agreement drafts, the assessment template and sample, and the ADRs that were
  only about selling or the owner's situation (0002, 0008, 0018, 0051, 0052, 0059, 0060, 0063, 0064, 0066). Their
  numbers are not reused.
- **Generalised:** counts and details from the profile of the legacy apps studied for their shape. The lessons stay
  in [migration-knowledge.md](../migration-knowledge.md) as general patterns.
- **The site moves in** as `site/` (it was the public `quelvo-site` repo, [ADR 0049](0049-public-site-repo.md)),
  with its own workflow. Its copy of `docs/blocker-scan/` is checked against the original in CI.
- Issue numbers in docs and ADRs written before this date refer to the private archive.

## Consequences

- No consulting offer, prices or engagement terms anywhere in this repo. Product wording still says what a migration
  produces; it does not sell one.
- `quelvo-corpus` stays private: the eval can't be run from a clone of this repo alone (superseded by ADR 0221). Making the synthetic apps
  public is possible later (their code is invented); the imported apps keep their own licences.
- The corpus jobs in `ci.yml` need the corpus GitHub App's secret in this repo before they can run.
- Cloudflare Workers Builds has to be pointed at this repo with root directory `site` before `quelvo-site` is archived.
