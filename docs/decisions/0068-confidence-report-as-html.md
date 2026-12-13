# 0068: The confidence report also comes as one self-contained HTML file, styled like the website

Date: 2026-12-06

## Context

Milestone 2 (#3, ADR 0063) makes the confidence report the deliverable of the verification-only offer. A buyer opens it
in a browser, forwards it, or prints it; a Markdown file asks them to have a viewer. The report was Markdown only
(ADR 0040).

## Decision

- **A second `IReportGenerator`, `HtmlReportGenerator`.** `quelvo report <result> --app <name> --format html` writes it.
  Markdown stays the default and stays supported.
- **Same content, shared wording.** The HTML shows the same sections and numbers as the Markdown. The verdict text, the
  request labels, the limits and the grouping helpers are shared with `MarkdownReportGenerator`, so the two cannot drift.
  No number is computed that the Markdown does not also show.
- **One file, nothing fetched.** Inline CSS, no script, no web fonts, no external requests, so it works offline and in an
  email attachment. The palette is the website's (quelvo-site `global.css`) with system fonts. A print style switches to
  a light palette.
- **Everything from the run is HTML-encoded.** Response bodies, URLs and headers come from the apps under test and are
  untrusted. Wording shared with the Markdown generator is encoded first, and only its backtick code spans are then
  turned into `<code>`.

## Consequences

- A change to report wording is made once, in `MarkdownReportGenerator`. A new section must be added to both generators.
- The look follows the site by copied values, not a shared stylesheet; a site restyle needs a manual update here.
- No dark/light toggle and no interactivity (collapsing long lists). Add them only if a buyer asks.
