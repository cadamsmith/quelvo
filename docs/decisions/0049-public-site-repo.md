# 0049: `quelvo-site` is a public repo, built with Astro on Cloudflare Workers, and ships without the blocker scan first

Date: 2026-11-28

## Context

Milestone 1 (#2, "Sell") lists the landing page from the mockup (`docs/site.md`) in `quelvo-site`, including the
free blocker scan. ADR 0001 named `quelvo-site` as a later repo but did not say whether it would be public. The owner
wants it public, so it can be linked from their personal site, and wants a first version out before every section is
ready, with a visible "work in progress" treatment.

Opening the site's source is safe only for what the site holds. The open questions were:

- The blocker scan runs the same rules as `quelvo scan`, which live in `src/Quelvo.Analysis` here (C#, MSBuild).
  Copying or porting them into a public repo would open them.
- The mockup's numbers ("0 behavioral differences", a climbing counter) are placeholders. Public git history keeps
  whatever is committed.
- Client case studies need the client's agreement before they are published (ADR 0018).

## Decision

- **`cadamsmith/quelvo-site` is public.** Code is MIT; the content (copy, pricing, report text, case studies) is
  © Quelvo, all rights reserved (`CONTENT-LICENSE.md` there).
- **Astro**, static output, plain CSS, Inter and JetBrains Mono self-hosted. GitHub Actions runs `astro check`, the
  build and an offline link check.
- **Cloudflare Workers** serves it as static assets (no Worker script), built from the repo by Workers Builds with a
  preview per branch. Cloudflare's setup now steers new projects to Workers rather than Pages; for a static site they
  do the same job. `wrangler.jsonc` points it at `dist/`.
- **Domain: `quelvo.dev`**, registered through Cloudflare on 2026-11-28 as the Worker's custom domain; the fallback
  address is `quelvo-site.cadamsmith.workers.dev`. quelvo.com and quelvo.io are registered by others (quelvo.com points
  at a Shopify store that isn't live; registered until 2027-07-12). The trademark part of ADR 0005's check is still open.
- **v0.1 ships the core page:** hero, the serializer diff example, how it works, the sample confidence report
  summary, pricing, and a call to action that links to the owner's personal site.
  A build strip at the top, styled as a running CI job, shows which sections are live and which are queued.
- **Numbers:** only the eShopModernizing (MVC) replay's, from `docs/samples/eshop-mvc-confidence-report.md`, kept
  with their source in `src/data/report.ts`. The JSON diff is labelled as an example of a known behaviour change.
  The mockup's placeholder numbers were never committed there.
- **The blocker scan is left out** until it has its own decision: either the rules are served by an API and stay
  private, or they are deliberately opened. Case studies are left out until the eShop write-up (#2) is done.

## Consequences

- The #2 landing-page item stays open until the blocker scan ships.
- Anything committed to `quelvo-site` is public: no client material, drafts or secrets go there, and a client case
  study is committed only after the client agrees.
- The site repo may not copy code from this repo. Shared facts (prices, report numbers) are copied as data with a
  pointer to their source, and must be updated there when they change here.
- The call to action points to a personal site for now; it moves to a Quelvo address once a domain exists.
