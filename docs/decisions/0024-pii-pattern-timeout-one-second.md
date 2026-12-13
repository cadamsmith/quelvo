# 0024: PII patterns time out after 1 second, not 100 ms

Date: 2026-11-25

## Context

[ADR 0023](0023-recorder-scrubbing-policy.md) gave every PII pattern a 100 ms match timeout. A timeout drops the
value or body as if it could not be parsed, so a timeout that is too short costs data, not a leak.

The patterns were measured when the scrubber was built (#46). On .NET 10, a release build, each built-in pattern took
25 to 80 ms on a 1 MiB body: 60 to 70 ms for `email` on HTML with `@` signs in it, and 25 to 80 ms for `card` on
text with many digits. The recorder runs on .NET Framework, whose regex engine is slower and has fewer
optimizations. A Debug test run under load also went over 100 ms once on a 1 MiB body. With 100 ms, ordinary large
pages would have been dropped.

## Decision

- Each PII pattern runs with a match timeout of **1 second** (`ScrubPolicy.PatternTimeout`).
- The `email` pattern is skipped when the text has no `@`, since no match can exist without one.
- A timeout still drops what the pattern was checking, as ADR 0023 says.

## Consequences

- A custom pattern that backtracks badly can hold the request thread for up to 1 second per value or body. That
  happens in the request-completed callback, after the response has been sent, so the client does not wait for it.
- Pattern speed on .NET Framework with a realistic 1 MiB page is still unmeasured. quelvo-corpus CI's large response
  is all `x`, so it barely runs the patterns. If real pages go over 1 second, the body is dropped and the recording
  says why; that is the signal to measure and revisit this.
- ADR 0023 is superseded in part: its 100 ms figure.
