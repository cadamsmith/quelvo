# 0007: Recording format shared between recorder and replay as linked source

Date: 2026-11-24

## Context

The plan puts the recording file format types in `Quelvo.Recorder.Web`, which targets `net48` because it runs
inside the legacy app. `Quelvo.Replay` (`net10.0`) must read the same format but cannot cleanly reference a
`net48` assembly. The plan's layout has no shared format project.

## Decision

The format types live in `src/Quelvo.Recorder.Web/Format/` (namespace `Quelvo.Recording`) and are **compiled into
both projects**: natively in the recorder, and as linked source in Replay. No extra project.

Those files must stay plain C# that builds for `net48`: classes with get/set properties, no records, no `init`,
no serializer attributes. `RecordingFormat.Version` is written into every exchange.

## Consequences

- One definition of the format, no drift, and the recorder stays a single small DLL with no extra dependencies
  to drop into a customer's app.
- The types exist in two assemblies, so they cannot be passed between them in-process. That never happens:
  the two sides only meet through recording files.
- If more code needs sharing, replace this with a `netstandard2.0` project (`Quelvo.Recording`) and supersede this ADR.
- Serialization is not chosen yet. The recorder should avoid heavy dependencies inside the legacy app.
