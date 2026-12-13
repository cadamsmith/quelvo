# 0197: Replay compares the migrated app against a saved legacy pass

Date: 2026-12-12

## Context

Milestone 2 (#3) lists "Emit the replay regression suite as runnable tests", and the ongoing verification offer
waits for it ([ADR 0062](0062-replay-suite-not-promised-yet.md)). A suite that runs on every deploy can't count on the
legacy app: it is retired once the migration ships. Until now, replay compared two running apps in one run, and both
passes had to happen in the same run:

- `HttpReplayRunner.RunAsync` ran both passes and diffed them in one method.
- `TimestampNormalizer` and `LocalDateTimeNormalizer` treat a date as noise only when it falls within the current
  run's time window, from a few minutes before it started until a minute after now ([ADR 0058](0058-normalizer-hardening.md)).
  A response saved yesterday carries yesterday's dates, which would all become meaningful differences.
- The result JSON written by `--out` keeps every legacy response, but not the databases' end state, the files' contents
  or each exchange's refreshed inputs.

## Decision

- **Replay is a pass and a compare.** `HttpReplayRunner.RunPassAsync` replays a recording against one target and
  returns a `ReplayPass`: each response and the inputs it refreshed, the skipped requests, the databases' end state, the
  folder changes, the stub calls and the sign-ins. `Compare(legacy, migrated)` diffs two passes. A two-app run is pass,
  pass, compare, so the diff rules, accept lists and `Clean` are the same in every mode.
- **A saved pass is the expected side.** `quelvo replay --legacy <url> --save-expected <file>` saves the legacy pass;
  without `--migrated` only the legacy app is replayed, and with it the migrated app is then compared against that
  pass in the same run. `quelvo replay --expected <file> --migrated <url>` replays only the migrated app and compares it
  against the saved pass (`RunAgainstAsync`). Only the requests the saved pass answered are sent, in recording order; a
  saved request the recording doesn't have stops the run, because the file came from another recording.
- **Each side has its own time window.** The saved pass keeps when it started and ended, with its machine's UTC offset.
  The diff engine normalizes the saved side with timestamp normalizers fixed to that window (`ForPass`), and the live
  side with the current run's. Database values are normalized per side too. A date outside both windows stays a real
  difference. Dated headers need no window: `Date`, `Expires` and `Last-Modified` are ignored, `Expires` is judged
  against its own response's `Date`, and a cookie's expiry is read only as "persistent".
- **The legacy pass is the one saved,** and the accept list is kept for later runs. This is the simplest assumption:
  the legacy app is the reference the migration was judged against. Saving the migrated app's clean pass instead would
  make the accept list unnecessary in later runs. The pass and compare split supports that too, if it's wanted.
- **The file is JSON with a format number** (`ReplayPassFile`, format 1). Another format is refused with a message to
  save it again. It can't be saved in the recording folder, because every `.json` file there is read as a recorded request.
- **Only a good pass is saved:** every request got a response (an error page counts) and every sign-in succeeded.
  Otherwise every later run would be unclean.

## Consequences

- A saved pass holds full response bodies and table rows that the recorder didn't scrub: it is as sensitive as the
  recording. It's kept with the recording, in the client's repository or quelvo-corpus, never in quelvo
  (CLAUDE.md hard rules). Tests in quelvo build passes from synthetic exchanges.
- Runs against a saved pass compare databases only with `--migrated-db`. The migrated app's databases must start
  where the legacy app's did when the pass was saved: replay resets them to their state at the start of the run, not
  to the saved pass's starting state. Seeding them is the hand-over's job, and goes in its docs.
- This isn't yet the runnable test suite. The proof on a real app is in quelvo-corpus: its eShop MVC `replay` job saves
  the legacy pass, and a `replay-expected` job on a fresh runner replays the hand-migrated app alone against it. The
  owner chose to keep the recording and the pass as CI artifacts rather than commit them (2026-12-12): the corpus,
  like quelvo, commits no recordings. So the proof covers "no legacy app", and the unit tests cover a pass days old.
  Next: emit an xUnit project that runs `quelvo replay --expected` once per recorded session.
- Normalizers that depend on the run, other than the two timestamp normalizers, still see only the current run. None
  do today.
