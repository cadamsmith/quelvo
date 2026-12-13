# 0062: The replay regression suite isn't promised until it can be handed over

Date: 2026-12-01

## Context

The live site said "Yours will leave with a replay suite you can run again on every deploy", and
[product.md](../product.md) listed a replay regression suite in every migration's deliverable. Emitting the suite as
runnable tests was an unchecked item in #2. An ongoing verification offer depended on that suite too. The site promised something that wasn't built.

## Decision

Decided by the owner.

- **Soften the claim** instead of building the suite before the first sale. The site promises the confidence report:
  the real requests replayed against both apps, with every difference fixed or explained.
- **Emitting the replay suite moves to Milestone 2** (ADR 0059).
- **Ongoing verification isn't offered** until the suite can be handed over.

## Consequences

- The deliverable in product.md and the assessment template's "Included" line name the confidence report, not a
  replay suite. Integration tests and a CI pipeline stay optional, quoted per engagement.
- No dependence on the client running the Quelvo CLI, so no tooling licence is needed in the first agreements.
- The recurring revenue line waits for Milestone 2.
