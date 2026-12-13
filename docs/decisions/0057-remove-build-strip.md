# 0057: The site's build strip and "work in progress" label are removed once every section is live

Date: 2026-12-01

## Context

ADR 0049 shipped quelvo.dev before every section was ready. A sticky build strip, styled as a running CI job, showed
which sections were live and which were queued. With the blocker scan (ADR 0056), all 8 sections in `docs/site.md`
are live, but the strip still said "site build running". Rewording it to "passed" read oddly.

## Decision

Decided by the owner on 2026-12-01: remove the strip from every page (cadamsmith/quelvo-site#13), and drop "work in
progress" from the footer (cadamsmith/quelvo-site#14), which now reads "site v0.1". The product's own status remains
the hero's "early access" line.

## Consequences

- A new section ships when it is ready. There is no longer a place on the page to show sections as queued.
- The site no longer calls itself a work in progress anywhere.
