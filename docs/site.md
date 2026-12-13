# Site (landing page)

- Built in [`site/`](../site/) (it was the separate `quelvo-site` repo until [ADR 0219](decisions/0219-open-source-fresh-repo.md)): Astro, served by
  Cloudflare Workers at <https://quelvo.dev> ([ADR 0049](decisions/0049-public-site-repo.md)).
- **v0.1** has the sections below (pricing was removed on 2026-12-09, ADR 0139); the case study (5) went live on 2026-11-29 and the blocker scanner (6) on
  2026-12-01, on rules published for it ([ADR 0056](decisions/0056-blocker-scan-rules-in-the-browser.md)). The hero shows
  the eShop replay's result statically, not animated. The build strip that showed queued sections was removed once all
  were live ([ADR 0057](decisions/0057-remove-build-strip.md)).

## Voice

Product voice: Quelvo records, replays and reports; no first person, no consulting. The status is "coming soon",
"built in the open", with no licence or date promised. "Built by cadamsmith" is in the footer only
([ADR 0139](decisions/0139-public-site-coming-soon.md), replacing ADR 0052's
consultant voice).

## Look

Dark terminal/diff aesthetic: Inter + JetBrains Mono, near-black ground, green = match, red = diff.

## Sections

1. **Hero.** "Your legacy app, on modern .NET. Behaving exactly the same." Plus a live split-screen replay
   (legacy vs .NET 10) with a climbing counter and "0 behavioral differences".
2. **Problem.** "Compiling isn't working" + the invoice JSON diff (date + decimal change).
3. **How it works.** Record → Migrate → Replay → Prove, plus the testing callout
   ("Most legacy apps have no tests. Yours will leave with a confidence report: every recorded request replayed
   against both apps, and every difference fixed or explained." It promised a replay suite until
   [ADR 0062](decisions/0062-replay-suite-not-promised-yet.md)).
   - **Why not just use an AI tool** (added 2026-11-30): Copilot and AWS Transform get it to build; replay checks it
     behaves the same, on anyone's migration. Vendor claims link to their docs ([ADR 0055](decisions/0055-site-names-copilot-and-aws-as-complements.md)).
4. **Sample confidence report** preview.
5. **Public case studies** (open-source migrations; candidates in [corpus.md](corpus.md)). Drafted in
   [case-studies/](case-studies/) and copied to the site only once the owner approves ([ADR 0050](decisions/0050-case-studies.md)).
6. **Free blocker scanner.** Paste `packages.config` / `web.config` → blockers, worst first, then a note that the full `quelvo scan` reads the code too.
   It runs in the browser on the package rules and the four single-file web.config rules of `quelvo scan`, published in
   [blocker-scan/](blocker-scan/). Nothing pasted leaves the page. No effort figure: the scan's relative band stays off the site because it is uncalibrated
   ([ADR 0056](decisions/0056-blocker-scan-rules-in-the-browser.md), [ADR 0141](decisions/0141-relative-effort-estimate.md)).
7. ~~**Pricing.**~~ Removed ([ADR 0139](decisions/0139-public-site-coming-soon.md)).
8. **CTA.** "Coming soon. Built in the open." / run the free scan / read the case study.
9. **Eval progress** (/evals, plus a strip under the hero): how far the nightly eval gets on the corpus, refreshed live
   from the `eval-data` branch ([ADR 0223](decisions/0223-nightly-eval-on-the-site.md)).

## Rules

- **Every number must come from a real run.** Until real runs exist, the mockup's numbers are placeholders and
  must not ship.
- No fake logos or testimonials.
- The second "compiles but broken" example is a real replay finding, not the planned camelCase JSON: a missing required
  parameter that MVC 5 failed and ASP.NET Core runs with 0. The owner approved it on 2026-12-11; its text is in
  [case-studies/missing-required-parameter.md](case-studies/missing-required-parameter.md), its numbers in the site's
  `src/data/missing-id.ts`.
