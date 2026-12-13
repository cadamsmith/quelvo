# 0026: HTTP replay runs one full pass per target, follows no redirects, keeps no cookies and skips requests it cannot send faithfully

Date: 2026-11-26

Amended by [0030](0030-replay-session-continuity.md): cookies are now kept per recorded session, and a redacted
antiforgery token is replaced with the one each target issued.

## Context

Milestone 1 (#2) needs `IReplayRunner`: send a recording to the legacy and the migrated app and collect a response
snapshot from each, so the diff engine can compare them. Separate checklist items cover state reset (`IStateResetter`),
auth and session continuity, side-effect stubs, a richer diff engine and the `quelvo replay` command. The runner has
to leave room for those without doing their job badly.

A recording is already scrubbed (ADR 0023): redacted header values are `[REDACTED]`, redacted query and form values
are `%5BREDACTED%5D`, and request bodies the scrubber cannot read field by field are not recorded at all
(`BodyOmitted`). The recorder also caps body size (`BodyTruncated`).

## Decision

`HttpReplayRunner` (`src/Quelvo.Replay/HttpReplayRunner.cs`):

- **One pass per target, not one request at a time across both.** Reset the legacy app's state, send every request to
  it in recording order, then do the same for the migrated app. Then diff each pair. Requests within a pass go one at a
  time, because later requests depend on what earlier ones changed. `IStateResetter` is called once per pass.
- **Redirects are not followed.** A `302` is compared as a `302` with its `Location`. Following it would turn
  POST → redirect → GET into one response and compare the wrong thing.
- **No cookies are kept.** A cookie jar would carry session state from one request to the next in a way the auth item
  has not designed yet, and would look like continuity without being it. Until that item lands, requests that need a
  signed-in session will fail the same way on both targets.
- **Requests are sent as recorded**, minus connection headers (`Host`, `Content-Length`, `Transfer-Encoding`,
  `Connection`, `Expect`, ...), `Accept-Encoding` (the default handler decompresses anyway) and any header whose value
  is `[REDACTED]`. Redacted query and form values are sent as the placeholder.
- **Requests that cannot be sent as recorded are skipped**, with the reason, in `ReplayResult.Skipped`: a body not
  recorded in full, a path the scrubber replaced with the placeholder, an unusable method, or a path that does not
  form a URI. Sending a made-up request gives a diff that means nothing.
- **Coverage stays visible.** `ReplayResult` counts requests replayed, requests with redacted input (they prove less:
  a login with a placeholder password fails the same way on both sides) and requests that got no response.
- **Response bodies** are kept as text for the same content types the recorder keeps (text/*, JSON, XML, JavaScript),
  decoded with the response's charset. Other bodies are null on both sides, so they are not compared yet. Headers are
  captured into the snapshot but not diffed yet; that belongs to the diff engine item.
- **Failures:** a request that gets no response (connection error, timeout, 100 s by default) becomes a snapshot with
  status 0 and an `Error`, so one bad endpoint does not stop a long run. If a target does not answer the **first**
  request, the run stops with an error: the app is almost certainly not running.
- **Base URLs** may include a path (an app under a virtual directory). The recorded path and query is appended to it,
  so a recording whose paths already include the virtual directory needs a base URL without it.

## Consequences

- `ReplayResult.Clean` needs at least one replayed request, a response from both targets to every one, and only
  harmless diffs. A run that skipped everything is not clean.
- A clean result today means "the same answers to the requests we could send, without sign-in, without state reset
  and without stubbed side effects". The confidence report must not claim more than that until those items land.
- The runner takes an `HttpMessageHandler` factory, so tests use fakes and a later auth item can wrap the handler.
- The text-type rule exists twice, in the recorder's `BodyCapture` and in the runner. It cannot be shared as linked
  source because `Quelvo.Replay.Tests` already links the recorder's capture files. If the rule changes, change both.
- `NotImplementedReplayRunner` is gone.
