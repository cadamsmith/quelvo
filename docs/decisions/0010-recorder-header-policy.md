# 0010: Recorder redacts unknown headers and records which ones it dropped

Date: 2026-11-24

Extended by [0023](0023-recorder-scrubbing-policy.md): the same rule for query, form and JSON fields, the built-in header sets, and a general `redacted` list in place of "redacted header names".

## Context

The recorder must never write customer secrets to disk, so the stub redacts a fixed list of credential headers
and keeps everything else. Profiling real legacy apps (issue #12) showed two problems with any fixed list:

- Some internal APIs take their **inputs** from custom request headers. Those headers are part of the request;
  without them a recording cannot be replayed.
- Custom headers can just as easily carry **credentials** (API keys, shared secrets) that no fixed list knows about.

A header's name does not say which of the two it is. Only someone who knows the app can tell.

## Decision

- **Default: redact.** A header the recorder does not recognize has its value replaced with a redaction marker.
- **Record what was dropped.** The recording stores the *names* of redacted headers, never their values, so replay
  can report "this request had a redacted header X" instead of producing an unexplained diff.
- **Per-app allow-list.** Each app's recorder configuration lists the headers that are real inputs and may be
  recorded in full. The list is built with the app's owner and reviewed like code.
- **Always redacted, not overridable by the allow-list:** `Authorization`, `Proxy-Authorization`, `Cookie`,
  `Set-Cookie`. Session and auth continuity in replay comes from logging in again per target, not from recorded
  credentials.
- **Always kept:** a small built-in set of standard, non-sensitive headers that affect behavior (for example
  `Accept`, `Content-Type`, `Accept-Language`, `If-None-Match`, `X-Requested-With`). The exact set is settled when
  the recorder is built.
- The same rule applies to response headers.

No code changes with this ADR. The recorder is built after the hand migration (Milestone 1, issue #2).

## Consequences

- The safe behavior needs no configuration: a forgotten header costs a replay that cannot run yet, never a leak.
- First recordings of a header-driven API will not replay until its allow-list exists. The dropped-names list makes
  that a few minutes of work, and it shows up at record time, not as a mystery later.
- Header names are written to recordings. Names are treated as non-secret; if an app encodes something sensitive
  in a header *name*, that app needs a custom scrubber.
- The recording format gains a "redacted header names" field (format version bump when implemented; see ADR 0007).
- The same question exists for query strings, form fields and JSON bodies. This ADR covers headers only; body and
  form scrubbing gets its own decision when it is designed.
- An assessment should ask the app's owner early: "do any clients send data or keys in custom headers?"
