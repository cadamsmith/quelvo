# 0056: The site's blocker scan runs in the browser on published package and web.config rules, and shows blockers only

Date: 2026-12-01

## Context

The site's free blocker scan (`docs/site.md`, section 6) was left out of v0.1 ([ADR 0049](0049-public-site-repo.md)).
`quelvo-site` is public, and the scan rules live here in `src/Quelvo.Analysis`. ADR 0049 named two ways out: serve the
rules from an API and keep them private, or open them on purpose. It also said the site may not copy code from this
repo.

What a visitor can paste is `packages.config` and `web.config`. Of the scan's rules, only these can fire on one of
those files:

- **Package rules:** all of `PackageAnalyzer.DefaultRules` (QV1001 to QV1008, QV1010, QV1011). QV1009 also needs the
  project file.
- **Web.config rules:** QV4001 (machineKey), QV4003 (HttpModules), QV4004 (Forms authentication) and QV4005
  (Membership/Role/Profile). QV4002 needs the `Web.*.config` transform files beside it.

These rules come from public knowledge: package names, and what Microsoft documents as gone in ASP.NET Core. The parts
that make Quelvo hard to copy are the codemods, recipes, replay engine and eval suite (CLAUDE.md, "Principles"), and
none of them is involved here. There is no effort estimator yet (a separate open item in #2), and every number on the
site must come from a real run.

## Decision

Decided by the owner on 2026-12-01:

- **The 14 rules above are published as data.** `PublicScanRules` writes them to `docs/blocker-scan/rules.json`.
  The site copies that file into `src/data/` and records the quelvo commit it came from. Recipe pointers stay out, because
  the recipes aren't public. The web.config rules' text moves into named `WebConfigRule` records, so the CLI and the
  file share one source. The checks themselves stay in code: the analyzer is not made data-driven.
- **The scan runs in the browser.** The site matches the rules with a small TypeScript port. Nothing pasted is sent
  anywhere, and the page has no analytics that touch it. This is a deliberate exception to ADR 0049's "no code copied":
  the matcher is a port of four checks, named by each rule's `trigger`, plus the package match. Findings carry package
  ids and versions, module names and the authentication mode, never keys, connection strings or app settings. A file
  that doesn't parse is reported as unreadable, not as clean.
- **Parity cases keep the two in step.** `docs/blocker-scan/cases/<name>/` holds synthetic `packages.config` and
  `web.config` files with an `expected.json`. A test here runs the real analyzers on each case and fails when
  `rules.json` or an `expected.json` is stale (regenerate with `QUELVO_UPDATE_BLOCKER_SCAN=1`). The site's CI runs its
  matcher on the same cases.
- **Blockers only, no effort figure.** Findings are listed worst first, in the order `BlockerRanker` uses. The result
  ends with the $1,000 assessment as the way to get an estimate. Section 6's "+ rough effort" is dropped until an
  estimator exists and has real runs behind it. (The scan's relative band, ADR 0141, stays off the site: it is
  uncalibrated.)
- **Licence:** the rules file is content. In `quelvo-site` it falls under `CONTENT-LICENSE.md` (© Quelvo, all rights
  reserved). It can be read but is not licensed for reuse. Opening it under a data licence belongs with #103, if that
  issue is ever taken up.
- QV4003 lists more than six modules as "A, B and more" rather than ", ...", which read as "...." before the next
  sentence.
- Two package messages lose their "(#51)" suffix. Like the recipe pointers, it pointed into this private repo; the
  issue is now named in a code comment.

## Consequences

- Changing a package rule or one of the four web.config rules means regenerating `docs/blocker-scan/` and copying it to
  `quelvo-site`, or the site's scan drifts from `quelvo scan`. The test catches the first step. The second is manual,
  like every shared fact in ADR 0049.
- A new single-file web.config rule needs a new `trigger` in the site's matcher as well as here.
- The rules are public from now on. A rule that should stay private can't be one of these 14.
- The #2 landing-page item can be ticked once the scan ships on the site.
