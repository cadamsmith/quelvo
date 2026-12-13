# 0027: Replay resets state with SQL Server database snapshots on a server it is given

Date: 2026-11-26

## Context

Replay sends every recorded request to the legacy app, then to the migrated app (ADR 0026). Both passes must start
from the same data, or the diff shows the first pass's writes instead of a behaviour difference. Milestone 1 (#2)
asks for `IStateResetter` with "SQL Server in Docker, snapshot/restore before each pass". `docs/architecture.md`
also notes apps that write to several databases in one request: those must be reset together.

Two ways to get back to a known state:

- **Backup and restore** (`BACKUP DATABASE` to a file, `RESTORE ... WITH REPLACE`). Works anywhere, but copies the
  whole database every pass.
- **Database snapshots** (`CREATE DATABASE ... AS SNAPSHOT OF`, `RESTORE ... FROM DATABASE_SNAPSHOT`). The snapshot
  holds only the pages changed since it was taken, so a revert costs about as much as the pass wrote. Available in
  every edition since SQL Server 2016 SP1, including Express and LocalDB.

## Decision

- **`SqlServerSnapshotResetter`** (`src/Quelvo.Replay/SqlServerSnapshotResetter.cs`) uses database snapshots.
- **Quelvo is given a server; it does not start one.** Each target maps to a list of `(connection string, database)`.
  Docker is how CI hosts the server, and how an engagement will usually run it, but the resetter works on any SQL
  Server it can reach. Getting a client's `.bak` onto that server is a separate step, not part of the reset.
- **The baseline is explicit.** `CreateBaselineAsync` snapshots each database as it is now, as `<db>__quelvo_baseline`,
  replacing an earlier one. `ResetAsync` reverts to it and fails if there is none, so a run cannot silently start from
  whatever state the last run left. `DropBaselineAsync` removes it.
- **A target lists every database it writes to,** and all of them are reset. Legacy and migrated may share databases,
  because their passes run one after the other. A target missing from the map is an error; one with an empty list
  resets nothing.
- **Revert:** set the database to `SINGLE_USER WITH ROLLBACK IMMEDIATE`, restore from the snapshot, set `MULTI_USER`,
  in one batch. If the restore fails, the batch sets `MULTI_USER` before rethrowing, so the app's database is never
  left single-user. A database with any other snapshot is refused with the other snapshots' names, because SQL Server
  reverts only a database that has exactly one.
- **The resetter connects to `master` without pooling.** A pooled connection inside the app's database would block
  its own switch to single-user mode.
- **Snapshot files are named on the server** (`<data file>.quelvo-baseline.ss`, next to each data file), so the path
  suits the server's OS whatever the client runs on. Names are quoted on the server with `QUOTENAME`.

## Consequences

- Every reset kills the app's open connections to that database. The app's pool may hand out a dead connection on
  the first request after a reset. SqlClient's idle connection resiliency may hide this; it has not been tested
  against a real app yet. If it shows up, the fix is a warm-up request per pass, not a change here.
- The login needs rights to create and drop databases and to alter and restore the app's databases (in practice
  `dbcreator` plus `db_owner` on each, or `sysadmin` on a throwaway server).
- Not supported by snapshots: FILESTREAM data, and databases with other snapshots (refused with a clear error).
  A database that needs either would need the backup-and-restore route.
- Tested in CI against SQL Server 2022 in a Linux container (`mcr.microsoft.com/mssql/server:2022-latest`), with a
  password generated per run. Not yet tested on LocalDB, where the legacy app runs today (ADR 0013).
- The `quelvo replay` command has to call `CreateBaselineAsync` (or take an existing baseline) before the first pass.
