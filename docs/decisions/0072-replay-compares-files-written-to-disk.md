# 0072: Replay compares the files each app writes to disk

Date: 2026-12-06

## Context

Apps write files while they handle requests: exports, uploads, generated reports. Replay compared responses, database
state (ADR 0028) and stubbed calls (ADR 0053), but not files, so a migrated app that wrote the wrong CSV, or wrote it
somewhere else, passed (#100, Milestone 2 replay coverage, ADR 0063). The fat-controller app in quelvo-corpus writes a
CSV to `App_Data/exports`.

## Decision

- **`quelvo replay --legacy-files <dir> --migrated-files <dir>`**, repeatable and paired by position, like the
  databases. A different count on each side is an argument error.
- **Per pass, not per request.** Each folder is read (every file's relative path, length, SHA-256 and last-write time) after the
  target's state reset and again at the end of its pass, after the stub settle wait. A file counts as written when its
  contents or its last-write time changed, so a rerun that rewrites a file left by an earlier run with the same bytes
  still compares it; by hash alone, such a rerun would compare nothing and pass. What the pass added, changed or
  removed is compared with what the other pass did, under one exchange id, `files`, as database diffs use `database`.
  Per-request attribution would mean reading every folder after every request; a file diff names the file instead.
- **Files are paired by relative path, case ignored, after the noise normalizers run on the path**, so
  `export-<timestamp of this run>.csv` pairs with the other side's export. A Windows legacy app and a Linux migrated app
  can differ in case.
- **Written files are compared like response bodies** (one code path, `CompareBodies`, with the field
  `file <path>`): valid UTF-8 without NUL characters as text with the noise normalizers; xlsx by cells and PDF by text
  (ADR 0070, 0071); anything else by hash (ADR 0069). Files over 64 MiB are compared by hash only.
- **One-sided changes are meaningful:** a file only one app wrote, or that one app removed and the other wrote. Both
  removing the same file is no difference.
- The result lists every file each target wrote or removed (`FilesWritten`, no contents) and says whether files were
  compared (`FilesCompared`); the confidence report has a "Files written to disk" row, and its limits say files were
  compared only in the folders given.

## Consequences

- An export that changed in content, name or folder is now a meaningful diff that names the file and line.
- **The folders are not reset between runs.** Leftovers can still cause false alarms, such as a file only one app's
  folder holds and that app removes: point the options at folders that start the same (empty, or restored by the
  caller) for a fair comparison. Restoring folders like the databases is left for later.
- Files written outside the folders given, and files written after a pass ends (a background job), are not seen.
- Every file in the folders is hashed twice per pass, which is slow for very large folders: give the export folder,
  not the whole app.
