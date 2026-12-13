# 0048: `quelvo migrate` runs the codemod pipeline in place, writes only what changed, and keeps each file's encoding

Date: 2026-11-28

## Context

Milestone 1 (#2) lists a `quelvo migrate` command. The Codemods item is done (ADR 0047 was the last of #26's list).
Until now the codemods only ran inside the wide-tier check (ADR 0025, ADR 0041), which reads an app into memory and
never writes it back. So there was no way to apply them to a real repo. The agent loop (build → fix → test → replay) is
a separate, later item on #2, and so is the first `ILlmClient`.

Writing back is where a pure in-memory pipeline can damage a client's repo:

- The wide-tier loader maps every binary file to an empty string. Writing the whole tree back would empty them all.
- It decoded text with a UTF-8 reader that drops the byte order mark and turns invalid bytes into U+FFFD. Legacy .NET
  source often has a BOM, and some files are Windows-1252 (an accented name in a comment) rather than UTF-8.
- It did not skip a `packages` folder. NuGet Gallery's `Views/Packages` is source, so the name alone can't be the rule.
  A packages.config solution restored on disk has a `packages/` folder next to the `.sln`, full of `content/*.cs` and
  `*.transform` files that file codemods would rewrite.

## Decision

- **One pipeline.** `CodemodPipeline` in `Quelvo.Codemods` holds the step order and the apply-and-recheck loop. It is
  pure: a tree in, a tree, per-step counts, notes and failures out. The wide-tier check and `quelvo migrate` both run it,
  so the order a migration runs in is the order the wide tier tests.
- **Loading and writing** are in `SourceTree` (`Quelvo.Analysis`), which the wide-tier check also uses.
  - A file with a NUL byte is binary. It is never written.
  - A UTF-8 file is written back as UTF-8, with its BOM if it had one.
  - A file that is not valid UTF-8 is read and written as Latin-1, so every byte a codemod leaves alone stays as it was.
    The output lists these files. A character a codemod adds that Latin-1 can't hold becomes `?`.
  - A new file is UTF-8 without a BOM.
  - Only files the run added, changed or deleted are touched. The others keep their bytes and timestamps.
  - A `packages` folder is skipped when a folder inside it holds a `.nupkg`, which every packages.config restore
    leaves (`Id.Version/Id.Version.nupkg`). A folder named `packages` with no `.nupkg` is source and is migrated. A
    `.sln` next to it is not a sign: a repo may keep its own libraries there. The output lists the skipped folders.
- **In place.** `quelvo migrate <path>` rewrites the folder it is given. The assumption is that the folder is under
  version control, so the diff is the review and reverting it is the undo. `--dry-run` lists the changes without
  writing, and `--json` writes the result as JSON, like `scan`. There is no dirty-tree check: the simplest version
  first.
- **Exit code** 1 when a codemod threw or was not idempotent on some file, or a file could not be written (read-only
  in a TFVC workspace, locked). The other changes are still written, and the failures are listed.
- **Honest output.** The command says that only the codemods ran, and that building, fixing and replaying are still
  done by hand.

## Consequences

- A client repo can get every codemod in one command. On the LegacyShop fixture, a second run changes nothing.
- The wide-tier check now reads non-UTF-8 files as Latin-1 instead of with replacement characters. For a file that is
  valid UTF-8 nothing changes.
- The `migrate` item on #2 covers the codemods. Wiring in the agent loop is that loop's own item.
- Still open: a dirty-tree warning, writing to a copy instead of in place, and choosing which codemods to run.
- Still open: a UTF-16 file has NUL bytes, so it is treated as binary and left out without a word. The output should
  list source files (`.cs`, `.config`, `.csproj`, `.cshtml`) that were read as binary.
