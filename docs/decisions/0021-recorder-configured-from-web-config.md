# 0021: The recorder can be switched on from Web.config alone

Date: 2026-11-25

## Context

Issue #40 runs `RecordingHttpModule` inside a legacy app under IIS Express for the first time. Until now the module
needed code at startup (`RecordingHttpModule.Sink = new FileRecordingSink(...)` in `Global.asax`), so every app it
was dropped into needed a compile-time reference to `Quelvo.Recorder.Web` and a rebuild. That holds for the corpus
apps in CI, and more so for a client's app, where changing and redeploying their code to record is a harder ask than
a config change.

## Decision

- The module reads one appSetting, `Quelvo.Recorder:Directory`. When it is set and code has not already set `Sink`,
  the module uses a `FileRecordingSink` on that folder. A relative path is taken from the app's root folder.
- Switching the recorder on is therefore: copy `Quelvo.Recorder.Web.dll` into `bin`, add the module under
  `system.webServer/modules`, add the appSetting. No rebuild.
- Code that sets `Sink` wins over the setting.
- The setting is read once per app domain (the first `Init`, under a lock), because IIS creates several
  `HttpApplication` instances and calls `Init` on each. Changing Web.config restarts the app domain anyway.
- A bad setting (for example a folder the app pool cannot create) is traced and leaves the null sink in place: the
  app keeps working and nothing is recorded, in line with "the module never fails a request" (ADR 0019).

## Consequences

- quelvo-corpus CI switches the recorder on by patching the published Web.config; the apps' source stays unchanged.
- A failed setting only shows in the trace output, so whoever switches recording on has to check that files appear
  (CI does: it fails when a request has no recording).
- Other settings (body cap, scrubbing allow-list from ADR 0010) can follow the same pattern when they are needed.
