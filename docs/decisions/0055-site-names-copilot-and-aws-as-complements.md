# 0055: The site names Copilot and AWS Transform as complements, and nobody else

Date: 2026-11-30

## Context

The owner wanted the site to make Quelvo's difference from the competition clearer. Re-checking the competitors on
2026-11-30 ([market.md](../market.md), issue #6) changed the picture:

- Copilot's upgrade agent and AWS Transform are free and check builds and tests. Copilot now generates
  "behavior-locking tests" before an upgrade. AWS says its generated tests "do not validate original code functionality
  in the modernized code". Neither states that it compares the running old and new apps.
- Swimm, Adapt Systems, Legacyleap and Modelcode Morph all claim some kind of parity or behavioral check. Morph's
  side-by-side "journeys" are close to replay. So "only" or "first" claims would be false.
- No competitor states that it can verify a migration done by someone else, or that its inputs are recorded real traffic.

## Decision

Decided by the owner:

- A new site section, "why not just use an AI tool", after How it works. It names **Copilot and AWS Transform**
  as tools a buyer may already be using, and Quelvo as the check on their output. Swimm and the other services are not named.
- Its four points: works on anyone's migration; real traffic, not generated tests; every difference written down,
  including what wasn't compared; prices and proof in public.
- Every claim about a vendor links to that vendor's own documentation, with the date it was read.
- "I'll verify a migration someone else did" is mentioned and routed to the assessment. It gets no price until the
  owner sets one.
- The hero adds one sentence: already migrated an MVC app with Copilot or AWS Transform, I can check it the same way.
- The claim is scoped to MVC and Web API. Both vendors turn Web Forms into Blazor Server, which HTTP replay can't
  compare ([ADR 0012](0012-webforms-to-razor-pages.md)), and the site says so.
- The section doesn't call either tool free: the Copilot cloud agent needs a paid plan, and AWS is free only within a cap.
- Not on the site: Web Forms → Razor Pages versus their Blazor Server ([ADR 0012](0012-webforms-to-razor-pages.md):
  only once it's shown to work), self-hosting, and the long tail. Those are "going to be better", not shipped.

## Consequences

- The section goes stale when Microsoft or AWS change what they check. Re-read both sources before changing the
  section, and update the date when you do.
- If either ships a comparison of the running old and new apps, the section's title is no longer true and gets rewritten.
- A priced "verification only" offer is an open owner decision.
