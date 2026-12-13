# 0040: `quelvo report` builds the confidence report from one replay result file and adds no number of its own

Date: 2026-11-27

## Context

Milestone 1 (#2) asks for a confidence report from real replay results and a `quelvo report` command, then a sample
report for eShopModernizing (MVC). The report is what a buyer reads; replay's own text output is written for whoever
runs it. The `ConfidenceReport` model in `src/Quelvo.Report` was a stub whose fields were filled in by hand
(endpoints covered, diffs with their resolution, open items, test suites delivered), so nothing tied its numbers to a
run, and CLAUDE.md requires every number in a report to come from one.

`quelvo replay --out` already writes the whole result as JSON: every exchange, diff, skipped request and sign-in, with
each accepted diff's reason from the accept file (ADR 0035).

## Decision

- **Input:** one replay result file, as written by `quelvo replay --out`. It is read back into `ReplayResult`, and the
  counts in the file are ignored: `ReplayResult` computes them again from the lists. A test writes a result and reads it
  back.
- **Command:** `quelvo report <result.json> --app <name> [--out <file>] [--date yyyy-MM-dd]`. Markdown to standard
  output, or to `--out`. The date defaults to today (UTC); `--date` makes a report reproducible. Exit 0 when the report
  is written, whether or not the replay was clean: the report says which. Exit 1 when the file is missing or is not a
  replay result, or the date is malformed.
- **Model:** `ConfidenceReport(AppName, Date, ReplayResult)`. The hand-filled fields are gone, so the report cannot
  carry a number replay did not produce.
- **Sections:**
  - the verdict, clean or not clean, and why not;
  - what was replayed: requests, distinct method and URL pairs, requests not sent, requests without a response,
    whether database side effects were compared, sign-ins per target;
  - the open, accepted and harmless counts, and how many requests have no open difference;
  - every open difference, by request, with both values shortened to 120 characters;
  - accepted differences grouped by their reason, with the fields and requests each covers (five listed, then
    "and N more");
  - harmless differences counted by field, a body or a table counting once however many regions or rows differ;
  - what the run does not cover: requests not recorded; database side effects when none were compared; side effects
    outside HTTP and the database, which replay has no stubs for yet; requests sent without inputs the recorder
    redacted, named with their counts; each skipped request; each failed sign-in.
- **The redacted `Cookie` header is not listed as missing.** Replay lists it among a request's redacted inputs, but it
  sends that session's own cookies in its place (ADR 0030), so nothing is missing. The report leaves it out of both the
  names and the request count, so its count can be lower than replay's "with redacted input".

## Consequences

- A report is exactly as good as its replay run. Fixes made in the migrated app before the clean run do not appear; the
  run that found them is a different result file. Showing "found and fixed" needs a second input, such as an earlier
  result. Not built.
- "Test suites delivered" is dropped until the replay regression suite can be emitted as tests (a separate #2 item).
- Every recorded request without an allow-listed `User-Agent` shows up as sent without a redacted input, so on today's
  eShop recording the limits section counts all 35. That is accurate, and it is what #59 is about.
- Only Markdown. Other formats can implement `IReportGenerator` later.
