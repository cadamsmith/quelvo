# 0034: Culture-formatted date-times count as noise only when they fall inside the replay run, on the replaying machine's clock

Date: 2026-11-26

Amends [0028](0028-diff-engine.md).

## Context

The eShop footer prints the session's start time with the en-US culture (`11/26/2026 7:11:11 PM` against
`… 7:11:18 PM`), one meaningful region on every page (#2 status comment of 2026-11-26). `TimestampNormalizer` only
knows ISO 8601 and `/Date(ms)/`. Legacy pages print `DateTime.Now.ToString()` and `{0:g}` dates often. Issue #66.

The "Normalizers" item on #2 asks for the timestamp normalizer to be **narrowed** to values the app generates: today
any changed ISO date is harmless (ADR 0028, Consequences). Widening it to culture formats the same way would make that
worse, for the formats legacy pages use most.

## Decision

- **A new normalizer, `LocalDateTimeNormalizer`,** for `d/M/yyyy` or `M/d/yyyy`, then a time `h:mm` with optional
  `:ss` and optional `AM`/`PM` (after a space, a no-break space or the narrow no-break space ICU puts there, or none).
  Only a date with a time: a bare date or time is too likely to be data. Others (`dd.MM.yyyy`, month names) wait for a
  run that shows them.
- **Only moments of the run.** A value is replaced with `<local-date-time>` only if it reads as a time from 5 minutes
  before the normalizer was created (the run's start: app start-up, a session that began before the first request)
  until 1 minute after the moment it is checked, on the **replaying machine's local clock**. A value without seconds
  stands for its whole minute. Month-first and day-first are both tried; a value matches if either reading is in the
  run. Anything else (a stored order date, yesterday, next week) stays a real difference.
- **One string at a time.** The rule needs no pairing of the two sides, so it fits `INoiseNormalizer` and every
  comparer as it is. The pairwise option in the issue (both sides within N minutes of each other) would need a new
  interface.
- `NormalizingDiffEngine.CreateDefault()` includes it, so the engine is created when the run starts; `quelvo replay`
  does that.
- `TimestampNormalizer` is not narrowed here; that stays on #2.

## Consequences

- The footer region disappears from every eShop page.
- **Time zones.** The window is on the replaying machine's local clock, so it works when the targets run on that
  machine or in its time zone (the corpus CI, and the default engagement setup of replaying from the staging host).
  A target in another time zone prints times outside the window, and they stay meaningful: the safe side.
- A stored date-time that falls inside the run (a row the replay itself wrote, shown on a later page) is harmless
  where it is printed in this format. That is the narrow form of the trade ISO timestamps already make for any date
  (ADR 0028), limited to the minutes of the run.
