# 0139. The public site shows no pricing or consulting: Quelvo is "coming soon", built in the open

## Context

quelvo.dev showed published prices (a $1,000 assessment, apps from $5,000 and from $15,000, fixed quotes), "Book an
assessment" buttons, and a first-person consultant voice ("I migrate your app", "I'm taking on consulting clients
now"). Selling starts only after Milestone 2 (ADR 0066, #114), so the site was offering something that is not on sale.
The owner wants the site to read as a product that is coming, one that may become open source, without committing to
a licence or a business model in public.

## Decision

On quelvo-site:

- No prices, no pricing section, no "Book an assessment" or "See pricing" links, no consulting wording.
- The copy speaks as the product ("Quelvo records… replays… shows every difference"), not in the first person.
  "Built by cadamsmith" stays in the footer only.
- The status is a "coming soon" tag with "Built in the open." That is true today (the site's source is public and MIT)
  and hints at open source without naming a licence or a date. The case study says Quelvo's repositories "aren't
  public yet", which is true and promises nothing.
- The free blocker scan, how it works, the comparison, the sample report and the case study stay. The main buttons now
  go to the free scan, the case study and "how it works".

The business plan is unchanged: the two offers (ADR 0063), the open pricing decisions (#7) and selling after
Milestone 2 (#114) stay as they are. This decision covers only what the public site says.

## Consequences

- Supersedes ADR 0052 (the site speaks as one consultant). `docs/site.md` is updated to match.
- The site's README calls the hero's status the "coming soon" line; it still changes when Web Forms replay ships.
- Before any selling starts (#114), the site needs a decision on what to show again: prices, an offer, or an
  open-source announcement. Nothing on the site today commits to any of them.

## Date

2026-12-09
