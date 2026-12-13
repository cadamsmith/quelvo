# 0143. Recorder safety settings: an off file, a sample rate and a body-size setting

## Context

Milestone 2 (#3) asks for "Recorder safety on a customer's server: measured overhead, a body-size cap, sampling, a
kill switch, and a test that it fails open". Both offers (ADR 0063) start with recording on the customer's server.

The recorder already capped bodies at 1 MiB (`RecordingHttpModule.MaxBodyBytes`), but only code could change the cap.
It already caught every error so that no request fails, and it already switched itself off when a scrubbing setting
could not be applied (ADR 0023). There was no way to stop it except removing it from `Web.config`, and no sampling.

Editing `Web.config` restarts an ASP.NET app, so a kill switch that is a `Web.config` setting would restart the
customer's app at the moment they want the recorder out of the way.

## Decision

A plain class, `RecordingGate` (in `Capture/`, so it is also tested on net10.0 as linked source), decides per request
whether to record. It reads three optional appSettings:

- **`Quelvo.Recorder:OffFile`**, default `App_Data/quelvo-recorder.off`. While the file exists, nothing is recorded.
  It is looked for at most every 2 seconds, so creating it stops new recordings within 2 seconds, with no restart.
  Exchanges already in flight are dropped too. `App_Data` is never served by IIS. If the file cannot be looked for,
  the gate counts as off.
- **`Quelvo.Recorder:SampleRate`**, from 0 to 1, default 1. Sampling is deterministic: request n (counted from 0) is
  kept when frac(n × 0.618…) is below the rate, a golden-ratio sequence. Over 1,000 requests it keeps 251 at 0.25
  and 100 at 0.1, the same on every run, so it is testable; a random sample is not. A fixed stride ("every fourth
  request") was rejected: one page load is several requests (page, CSS, script, icon) in a repeating order, and a
  stride can line up with it and record the same asset every time. A test checks that a repeating four-request
  pattern has all four positions sampled. Sampling counts requests, not users or sessions, which is simpler but can
  split a flow such as sign-in and the next page.
- **`Quelvo.Recorder:MaxBodyBytes`**, a whole number above 0. Unset, the 1 MiB default stays. Set, it replaces any
  value code gave `MaxBodyBytes`: the appSetting is the operator's control.

An unreadable sample rate or body size switches recording off, as for any setting the recorder cannot apply
(ADR 0023). The gate never affects the request: it only decides whether the recorder looks at it.

## Consequences

- `docs/install.md` documents the three settings and how to stop recording without a restart, and says they are not
  in the released 0.1.0 package. Releasing them means tagging `main`, which is the owner's call.
- `docs/install.md` still says to record on a test or staging server until the rest of the line is done.
- Tested on net10.0 only, against the gate class: defaults, invariant-culture parsing, bad values, the off file
  appearing and disappearing on a fake clock and on disk, a failing file check, the sample's counts and a repeating
  four-request pattern. The module's wiring builds for net48 but has not run under IIS in this change.
- Still open on this line: measuring the recorder's overhead, and a test under IIS Express that the app keeps serving
  when the recorder fails. Both need Windows, so they belong in quelvo-corpus's Windows workflow (#80), where the
  recorder already runs.

## Date

2026-12-09
