# 0071: PDF downloads are compared by their text, read with PdfPig

Date: 2026-12-06

## Context

ADR 0070 compares xlsx downloads by cell values; PDFs were still compared by hash (ADR 0069), so a PDF from a new
library, or with a new creation date in its metadata, is a meaningful "binary body differs" even when every word is the
same. Reading PDF text needs a parser: unlike xlsx, the format can't sensibly be read with the base library. This
finishes #96.

## Decision

- **PdfPig 0.1.16** (Apache-2.0, pure managed code, no native dependencies, widely used) reads PDFs in
  `Quelvo.Replay` only. Its writer also lets the tests build their own PDFs, so no PDF fixtures are copied from
  anywhere.
- **What is compared:** the words on each page, grouped into lines by baseline (top of the page first) and each line's
  words left to right, joined by one space: `page 1<TAB>Total 12.50`. The order a writer drew the text in, fonts, metadata
  (creation date, producer), images and vector drawing do not count. The lines are compared like a plain-text body,
  with the noise normalizers, so a timestamp of this run is harmless and the origin rule (ADR 0033) applies.
- **No text means no text comparison.** A PDF with no words at all (scanned pages, only images) and a workbook with no
  value cells (only charts) are compared by hash, so two different such files are never "content equal". A page
  without words in a PDF that has words elsewhere is still one `page N` line, so a page added or lost is a difference.
- **Detected by the bytes:** `%PDF-` in the first kilobyte. A PDF PdfPig can't open (damaged beyond its lenient mode,
  encrypted with a user password), past 2,000 pages, or past 64 M characters of text falls back to the hash comparison.
  Any exception from the parser means that fallback: it reads untrusted bytes.
- **One wording for both formats:** same content in different bytes is one harmless diff, "bytes differ, content equal"
  (it said "cell values equal" in ADR 0070).

## Consequences

- #96 is done: the common generated documents are compared by what a reader sees.
- Not covered by text comparison: text that is an image (scanned pages; compared by hash instead), layout and styling (a line that moved to another page, a changed
  font or colour), and word splitting that differs between writers: a library that spaces letters so the extractor
  reads `Tot al` gives a meaningful diff. That errs on the side of a false alarm, as ADR 0069 does.
- A second third-party parser runs on response bodies. It runs in the replay process on bytes from the customer's own
  apps, never on anything from outside.
- #100 (files written to disk) can reuse `PdfText` and `SpreadsheetText`.
