# 0069: A non-text response body that differs is a meaningful diff, compared by hash

Date: 2026-12-06

## Context

Replay decodes only text bodies (`DecodeBody`). A PDF, spreadsheet or image became a null body on both sides, and the
diff engine treated null and null as equal. A download whose content changed in a migration passed, and a clean report
overstated what was checked (#96, Milestone 2 replay coverage, ADR 0063).

## Decision

- **Part 1 only, here:** `ResponseSnapshot` carries `BinaryHash` (SHA-256, hex) and `BinaryLength` for a non-empty body
  that is not text. `NormalizingDiffEngine` reports a difference in the hash as one meaningful `body` diff, worded
  "binary body differs: N bytes, sha256 ...". A binary body against no body or a text body is also meaningful.
- **No normalization of bytes.** There is no noise handling for binary content, so a library upgrade that changes the
  bytes without changing what a reader sees is reported as a difference. That is the safe direction: a false alarm, not a
  silent pass.
- **Part 2 is not done:** comparing PDFs by extracted text and xlsx by cell values stays open in #96. It would turn
  those false alarms into harmless or equal results.

## Consequences

- Replays of apps with downloads can now be unclean where they were clean before. Accept such a diff with a reason
  (ADR 0035) until part 2 lands.
- #100 (files written to disk) can reuse the same hash comparison for binary files.
