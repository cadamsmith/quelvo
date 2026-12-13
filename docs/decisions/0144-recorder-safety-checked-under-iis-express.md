# 0144. Recorder safety checked under IIS Express, and its overhead measured

## Context

Milestone 2 (#3) asks for "Recorder safety on a customer's server: measured overhead, a body-size cap, sampling, a
kill switch, and a test that it fails open". ADR 0143 added the off file, the sample rate and the body-size setting,
tested on net10.0 only. The module itself only runs on Windows under IIS. quelvo-corpus's "Build legacy apps" workflow
already runs it under IIS Express on hosted Windows runners.

## Decision

quelvo-corpus runs `synthetic/recorder/safety.ps1` in the read-only API job, after the existing recording check
(quelvo-corpus #49). The job's recorder pin moved to quelvo v0.2.0 (`fa99f23`), and the replay and report pins
stayed where they were. The script restarts IIS Express on the published site, with its own `Web.config`, recording
folder and trace log for each part:

1. **Off file:** a request before it is recorded. While it exists, 20 GETs and a JSON POST are all served, and none
   is recorded. After it is deleted, recording resumes. No trace errors.
2. **Unreadable `Quelvo.Recorder:SampleRate` (`half`):** 10 probe requests and the app's own API are served, nothing is
   recorded, and the trace says "settings not applied, recording is off".
3. **A recording folder that cannot be created** (a file in its way): 10 GETs and a JSON POST are served, and the
   failure is traced.
4. **Overhead:** four kinds of request, timed one after another from the same runner, with the module registered and
   without it. Three rounds alternate between the two, each starting IIS Express afresh and warming up with 20
   untimed requests per kind, then timing 100. No pass/fail threshold: there is no basis for one yet.

The first run (quelvo-corpus #49, run 48439805514, 2026-12-10) passed all 53 checks. The recording check on the new
pin passed too (66 checks, 28 recordings). Overhead, 300 timed requests per side:

| Request | Median without | Median with | Difference | p90 without | p90 with |
| --- | --- | --- | --- | --- | --- |
| GET probe, 2 bytes | 1.36 ms | 1.81 ms | +0.45 ms | 1.52 ms | 2.07 ms |
| GET API, five ports from LocalDB | 2.08 ms | 2.58 ms | +0.50 ms | 2.40 ms | 2.86 ms |
| POST JSON echo, 28 bytes | 1.37 ms | 1.76 ms | +0.39 ms | 1.55 ms | 1.99 ms |
| GET probe, 2 MiB of text | 12.17 ms | 44.99 ms | +32.82 ms | 16.12 ms | 55.80 ms |

## Consequences

- Small requests cost about half a millisecond more. A 2 MiB text response cost about 33 ms more, close to four times
  as long. Why is not known: the response filter, the copy of up to 1 MiB, scrubbing that copy, and writing it to
  disk are each possible, and none was measured on its own. Finding out is proposed in #214, not part of this line.
- These are one hosted runner's numbers, on IIS Express, with sequential requests from the same machine. A customer's
  IIS, hardware and concurrency will differ. `docs/install.md` gives the numbers and says to measure on staging with
  the app's own traffic before recording in production.
- The checks run on every corpus CI run that builds the read-only API, which adds about a minute of Windows time
  (#80 counts those minutes).
- With ADR 0143 and this, every part of the checklist line is done.

## Date

2026-12-10
