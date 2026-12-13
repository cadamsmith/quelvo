# 0029: `quelvo replay` takes two running apps and optional database connection strings, baselines the databases itself, and exits 3 when the result is not clean

Date: 2026-11-26

## Context

Milestone 1 (#2) asks for a `quelvo replay` command. The runner (ADR 0026), the state resetter (ADR 0027) and the diff
engine (ADR 0028) exist but have only been run by tests. The command is what a corpus job, and later an engagement,
runs against a real legacy app and its migrated copy.

## Decision

```
quelvo replay <recording folder> --legacy <url> --migrated <url>
              [--legacy-db <connection string>]... [--migrated-db <connection string>]...
              [--out <result.json>]
```

- **The apps are already running.** The command does not start, build or deploy them: how an app runs (IIS Express,
  IIS, Kestrel, a container) differs per app and per engagement, and the corpus scripts already know how.
- **Databases are given as connection strings**, one option per database, repeated. The database name is the
  connection string's `Initial Catalog`, which is required. `--legacy-db` and `--migrated-db` must be given the same
  number of times: databases are compared in pairs, by position (ADR 0028). Connection strings are never printed,
  since they can hold a password.
- **With databases, the command takes the baseline itself**, at the start of the run, from whatever state the
  databases are in, and drops it at the end. The databases are left as the migrated pass left them. So the caller
  prepares both databases to the state the recording started from (in the corpus: created and seeded by the app on its
  first request), then runs the command. Taking an existing baseline is not supported yet.
- **Without databases, state is not reset** and database side effects are not compared. The output says so on its
  first lines and in the summary, so a clean result cannot be mistaken for more than it is.
- **Output:** a short text summary (counts, then each meaningful diff under its request, each side shortened to
  200 characters, then skipped requests). `--out` writes the whole `ReplayResult` as JSON, every response included,
  for tools and for the confidence report.
- **Exit codes:** 0 clean, 3 finished but not clean, 1 when the run could not be done (bad arguments, an unreadable
  recording, a target that does not answer the first request, a SQL Server error). 2 stays the "not implemented"
  code of the other commands.

## Consequences

- A CI job can tell "the apps differ" (3) from "the replay itself broke" (1), and choose to fail on either.
- The command has no way yet to accept known differences (`Cache-Control: private`, the renamed session cookie):
  every run against a real app is expected to exit 3 until that exists. That is a later item, not part of this one.
- Recordings are read from a folder and the result JSON contains full response bodies. Both stay out of git
  (hard rules); in CI they are kept as workflow artifacts only.
- Tested by unit tests with two small HTTP listeners. Its first run against real apps is the eShop MVC replay job in
  `quelvo-corpus`.
