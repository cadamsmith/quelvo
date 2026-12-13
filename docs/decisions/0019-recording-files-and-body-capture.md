# 0019: Recording files are hand-written JSON, one per exchange; form bodies are not recorded yet

Date: 2026-11-25

**Superseded in part by [0023](0023-recorder-scrubbing-policy.md):** form posts are now recorded, scrubbed field by field. The rest stands.

## Context

Issue #2 ("Record") asks for request and response bodies, a file sink that writes one JSON document per exchange at
format version 1, and a loader in Replay. [ADR 0007](0007-shared-recording-format.md) left serialization open and asked
that the recorder avoid heavy dependencies, because it runs inside the customer's legacy app:

- System.Text.Json is a NuGet package on net48. It brings `System.Memory`, `System.Buffers` and other assemblies that
  legacy apps often already carry at other versions, which means binding-redirect conflicts in someone else's app.
- `DataContractJsonSerializer` ships with .NET Framework but writes dictionaries as key/value arrays and dates as
  `/Date(...)/`, a format nothing else reads naturally.

Scrubbing is still the fixed five-header list. Body capture is the first code that can write request data to disk,
and a login form post carries a password.

## Decision

- **Serialization.** The recorder writes JSON with a small hand-written writer (`RecordingJsonWriter`, no
  dependencies). Property names are camelCase; dates use the round-trip `"o"` format, doubles `"G17"` (`"R"` does
  not always round-trip on .NET Framework x64), all in the invariant culture, so values read back equal from either
  runtime. Replay reads the files with System.Text.Json (`RecordingLoader`).
- **Files.** `FileRecordingSink` writes each exchange to its own file, `{startedAt UTC}-{id}.json`, so concurrent
  requests never share a file. It writes a `.tmp` file and then renames it; the loader skips `.tmp` files, sorts by
  `startedAt`, and rejects any format version other than the one it knows.
- **Bodies.** Only text bodies are kept: `text/*`, JSON, XML and JavaScript, decoded with the content type's charset
  (UTF-8 when there is none). Other bodies are recorded as a byte count with a reason in `bodyOmitted`. Bodies longer
  than the cap (1 MiB by default) are kept truncated, with `bodyTruncated` set and the real length in `bodyBytes`.
  A response with a `Content-Encoding` other than `identity` is omitted too: when the app compresses the body itself
  (a gzip action filter is common in MVC 5 apps), the recorder sees compressed bytes. IIS's own compression runs
  after the recorder and does not affect it.
- **Form posts are not recorded** (`application/x-www-form-urlencoded`, `multipart/form-data`): only their length and
  a reason. This lasts until form-field scrubbing exists (issue #2, "Scrubbing"). It is not a setting.
- **Format version stays 1.** The body fields are added to version 1 because no recording has ever been written:
  the only sink before this was `NullRecordingSink`.
- **Testing.** The capture code (`Quelvo.Recorder.Web/Capture/`) does not use System.Web and is compiled as linked
  source into `Quelvo.Replay.Tests`, which checks that what the recorder writes, the loader reads back equal.
- **The module never fails a request.** Every handler catches all exceptions, traces them and drops that exchange.

## Consequences

- The recorder stays one DLL with no package dependencies.
- The writer and the format types must change together; the round-trip test catches drift.
- Tests run the capture code on .NET, not net48. Its behaviour inside the IIS pipeline (when the response filter gets
  its last bytes, reading `InputStream` after the app has) is unconfirmed until the recorder runs under IIS Express
  (ADR 0013). The module reads the response body when the request completes, on the assumption that the filter can
  still receive bytes after `EndRequest`.
  *Update 2026-11-25 (issue #40):* under IIS Express the response assumption held. The request assumption did not:
  a body the app read and then disposed was recorded as empty. Request bodies now go through a request filter
  ([ADR 0022](0022-request-bodies-through-a-request-filter.md)).
- Recordings of form-driven apps (Web Forms postbacks, MVC form posts, logins) cannot be replayed yet: the request
  body is missing. Form-field scrubbing is the next Record step for that reason.
- Response bodies can contain personal data. Until configurable PII scrubbing exists, recordings are only made on
  corpus apps with synthetic data, never on customer traffic.
