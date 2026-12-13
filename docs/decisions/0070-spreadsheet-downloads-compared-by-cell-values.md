# 0070: Spreadsheet downloads are compared by cell values, not bytes

Date: 2026-12-06

## Context

Since ADR 0069, a non-text response body that differs is one meaningful "binary body differs" diff. That is safe but
noisy: a migration that moves an export from EPPlus 4 to a current EPPlus or to ClosedXML changes the bytes of every
xlsx file even when every cell is the same, so each download needs an accept rule (ADR 0035). #96 part 2 asks to compare
generated documents by what a reader sees. xlsx comes first because it needs no new package: it is a zip of XML parts.
PDF needs a text-extraction library and is a separate step.

## Decision

- **Read xlsx in replay with the base library only** (`System.IO.Compression`, `XmlReader`, DTDs prohibited, a size cap
  per part and a cap of one million cells). `SpreadsheetText` turns a workbook into one line per cell,
  `Sheet!B2<TAB>value`, in the workbook's sheet order (resolved through the relationships, not file names).
- **Detected by the bytes, not the content type.** MVC 5 apps often send xlsx as `application/octet-stream`. A body
  that is a zip with a workbook that lists sheets is read; anything else (docx, a broken zip, an out-of-range shared
  string) falls back to the hash comparison of ADR 0069.
- **What counts as the same:** shared and inline strings read the same; rich-text runs are joined and phonetic runs
  (`rPh`) dropped; numbers are canonical (`12.50` reads `12.5`); booleans read `TRUE`/`FALSE`; cells with only a style
  are skipped; styles, widths and other parts are ignored. A formula with no cached value (EPPlus writes those unless
  the workbook was calculated) reads as the formula, `=SUM(B2:B4)`, so the cell does not disappear.
- **How it is reported:** `ResponseSnapshot.ContentText` holds the text; `Body` stays null for non-text bodies. When both
  sides have content text, it is compared like a plain-text body, so the noise normalizers apply (a "generated at"
  timestamp of this run is harmless) and each changed region names its cells. Same cells in different bytes are one
  **harmless** diff, "bytes differ, cell values equal", so the report still shows the download was checked and how.
- **The origin rule applies to cell text like any body** (ADR 0033): a cell that links to the legacy app on both sides
  is meaningful, even when the two files are byte for byte the same, and each side's own origin is noise.

## Consequences

- An xlsx export that only changed library now replays clean; a changed cell is a meaningful diff that names the cell.
- Not covered: number formats and date styles (a date is a serial number in a cell; a changed format is not seen),
  legacy `.xls` (BIFF), charts, images and comments in the workbook. A date serial number is not recognised as a
  timestamp of the run.
- PDF text comparison is still open in #96; until it lands a changed PDF is a "binary body differs" diff.
- #100 (files written to disk) can reuse `SpreadsheetText` for xlsx files.
