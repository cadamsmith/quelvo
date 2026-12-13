# 0028: The diff engine compares headers by rule, JSON by structure, HTML as normalized text, and databases at the end of each pass

Date: 2026-11-26

Amended by [0032](0032-text-diff-every-region.md): a text body now reports every differing region, not only the
first.

Amended by [0058](0058-normalizer-hardening.md): timestamps and GUIDs count as noise only when the run generated them;
framework cookie renames are paired; a reordered JSON array is one diff.

## Context

Milestone 1 (#2) asks for a diff engine covering "headers, JSON-aware body diff, DB side-effect diff". Before this,
`NormalizingDiffEngine` compared the status code and the whole body as text after the regex normalizers, ignored
headers, and reported a difference as both whole bodies. The runner (ADR 0026) already captured headers into each
snapshot, and the state resetter (ADR 0027) gives both passes the same starting data, so what each pass writes can be
compared.

Separate checklist items cover normalizers for ordering and cookie names, the hardening of the timestamp/GUID and
antiforgery normalizers, and Web Forms replay. The engine has to leave room for those without doing their job.

## Decision

**Classification** stays as before: a difference that disappears once the noise normalizers have run is
`Harmless`; anything left is `Meaningful`. Nothing is judged beyond that here.

**Headers** (`HeaderComparer`), by name, case-insensitively:

- **Ignored:** `Date`, `Connection`, `Keep-Alive`, `Transfer-Encoding`, `Content-Length` (the body comparison covers
  it, and decompression changes it), `Age`, `Via`.
- **Harmless when different:** headers that name the server or framework (`Server`, `X-Powered-By`,
  `X-AspNet-Version`, `X-AspNetMvc-Version`, `X-SourceFiles`), validators and dates (`ETag`, `Last-Modified`,
  `Expires`) and request ids (`Request-Context`, `Request-Id`, `X-Request-Id`, `X-Correlation-Id`, `traceparent`,
  `tracestate`). They are still listed, so a reader sees them.
- **`Content-Type`:** media type and parameters compared without case; parameter order ignored.
- **`Location`:** an absolute http(s) URL is reduced to its path, query and fragment, because the two targets run on
  different hosts. Equal after that is harmless.
- **`Set-Cookie`:** cookies are compared by name, and each by its attributes in lower case. Values are not compared
  (session ids, tokens); nor are expiry dates, only whether there is one. A renamed cookie
  (`ASP.NET_SessionId` against `.AspNetCore.Session`) is meaningful until the cookie-name normalizer exists.
- **Comma lists whose order means nothing** (`Cache-Control`, `Pragma`, `Vary`, `Allow`, the CORS lists) compare as
  sets of tokens, without case.
- **Everything else:** trimmed values, then normalized values. A header only one side sends is meaningful.

**Bodies:**

- If either request got no response, only the status is compared: the error is in the snapshot already.
- **JSON** (`JsonBodyComparer`) when the content type says JSON, or when it is missing or `text/*` and the body
  starts with `{` or `[` (MVC 5 sometimes sends JSON as `text/html`). If either side does not parse, the text
  comparison is used. Each difference is reported at its JSONPath, as `body $.items[1].name`. Property order is
  ignored. A property that only changed case (`CustomerName` → `customerName`) is reported once as `(name)` and its
  value is still compared. Numbers that are equal but written differently (`1.50` and `1.5`) are harmless. Arrays
  are compared by length and then position by position: order can be behaviour, and the ordering normalizer is a
  separate item.
- **Other text** (`TextBodyComparer`) is compared after normalization. For HTML and XML, runs of whitespace count as
  one space and whitespace between tags as none: Razor on ASP.NET Core lays out whitespace differently from MVC 5 and
  Web Forms, and a browser shows both the same. This can hide a difference inside `<pre>` or `white-space: pre`
  content. Plain text keeps its whitespace.
- A text diff shows each side around the first difference, with its line number (`line 12: …`), not both bodies
  (superseded by ADR 0032: one diff per differing region).
  The full responses are in `ReplayResult.Exchanges`.
- One body or table reports at most 50 diffs (`MaxDiffsPerItem`); one more diff sums up the rest and is meaningful
  if any of them is.

**Database side effects** (`DatabaseStateComparer`, `SqlServerStateCapture`):

- **End of pass, not per request.** With `HttpReplayRunner.DatabaseCapture` set, each target's databases are read
  right after its pass and before the next reset, so a shared database works. Both passes start from the same
  baseline, so whatever differs at the end is what the two apps wrote differently. Diffs have the exchange id
  `database`. Telling which request caused a difference would need a capture after every request; that costs a full
  read per request and is left until a real run shows it is needed.
- **Pairing:** databases by position in each target's list (the migrated app may use a different database name),
  tables by schema and name, rows by primary key. Rows the key does not pair (no key, or keys the app generated)
  are then paired by content: identical first, then identical after normalization (harmless). What is left was
  written by one side only. Rows are shown as `Column=value` lists; a null is `NULL`, never equal to an empty string.
- **Ignored tables:** `dbo.__MigrationHistory` (EF6) and `dbo.__EFMigrationsHistory` (EF Core). The legacy and
  migrated apps keep different ones by design.
- **Capture:** every user table, every column except `rowversion` and CLR-typed columns (geography, geometry,
  hierarchyid; reading them needs extra packages), which are listed in `SkippedColumns`. Values become invariant
  text: dates as ISO 8601 (so the timestamp normalizer sees them), binary as hex, or a SHA-256 over 64 bytes. At most
  50,000 rows per table (`MaxRowsPerTable`); a larger table is marked truncated and reported as not compared,
  as a meaningful diff, because a partial read proves nothing about the rest.
- `ReplayResult.DatabaseCompared` says whether the database was compared at all.

## Consequences

- A clean result can now cover response headers and, with a capture, database writes. The confidence report must
  say when `DatabaseCompared` is false.
- **Expect meaningful header diffs on real runs before any app is wrong.** MVC 5 on IIS sends
  `Cache-Control: private` and ASP.NET Core does not; the session cookie is renamed. These are real differences that
  someone must accept or fix. Accepting known ones per run is a later item, not a reason to hide them here.
- **The timestamp and GUID normalizers make any change of a date or GUID harmless**, in responses and in rows. A
  migrated app that stores the wrong date is not caught by the diff. Hardening the normalizers is a separate item on
  #2; it should narrow them to values the app generates.
- Changes inside a JSON array that was reordered show as many diffs. The ordering normalizer will fix that.
- HTML is compared as normalized text, not as a DOM: attribute order and quoting differences are meaningful.
  Worth revisiting if the first real eShop replay shows them often.
- `IDiffEngine` has a second method, `CompareDatabases`. `NormalizingDiffEngine` is still the only implementation.
- Tested with unit tests and, for the capture, against SQL Server 2022 in Docker in CI. Not yet run against a real
  recording of eShop.
