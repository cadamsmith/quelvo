# 0022: Request bodies are captured through a request filter

Date: 2026-11-25

## Context

[ADR 0019](0019-recording-files-and-body-capture.md) had the recorder re-read `Request.InputStream` at `EndRequest`,
assuming the stream could still be rewound and read after the app had read it. Issue #40 ran the recorder inside the
synthetic read-only API on IIS Express (quelvo-corpus CI), with a probe handler for request shapes the app does not
make. Findings, from the recording that CI's .NET 10 check loaded with `RecordingLoader`:

- When the app reads the body inside `using (new StreamReader(Request.InputStream))`, which is common, the stream
  reads as empty afterwards. The recorder knew the length (27 bytes) and recorded an empty body.
- When the app reads without disposing (as MVC 5's JSON value provider does) or never reads, the re-read works.
- The "chunked request bodies are recorded as empty" gap listed in #40 is real, for large bodies the app never reads.
  A 27-byte chunked upload has a `ContentLength` at `EndRequest` whether or not the app read it (IIS read it whole
  ahead of the app). A 256 KiB chunked upload the app read is captured; one the app never read has no length, and
  the recorder recorded no body and no reason.
- On the response side the assumption held: flushed responses, `TransmitFile`, `WriteFile` and a body over the cap
  are all recorded correctly.

Reading the body at `BeginRequest` instead would also survive the dispose, but it forces the request into ASP.NET's
classic read mode, so an app calling `GetBufferlessInputStream` or `GetBufferedInputStream` later would throw. That
breaks the rule that the recorder never changes or fails a request.

## Decision

- At `BeginRequest`, for requests whose content type is text (so never form posts), the module installs a
  `CapturingReadStream` as `Request.Filter`, wrapping the stream the `Request.Filter` getter returns. ASP.NET reads the
  body through it when the app first needs the body, so the copy is kept whatever the app does with the stream after.
- At `EndRequest`, a body that went through the filter is used. Otherwise the module falls back to re-reading
  `InputStream` as before (for example when the app never read the body, or another module read it before the filter
  was installed). A re-read that returns nothing is recorded as "body could not be read", not as an empty body.
- A chunked text body with no `ContentLength` at `EndRequest` is read to the end there, to capture it and count it.
  The app has finished with the request by then, so the read cannot change what it saw. A chunked form post or
  non-text body is not read; it is recorded as omitted with 0 bytes, because its length is not known.
- A body the app read with `GetBufferlessInputStream` is not captured: it does not go through the filter and cannot be
  re-read. It is recorded with its length and the reason.

## Consequences

- Checked under IIS Express by quelvo-corpus CI: with the filter installed, reads through `InputStream` (disposed or
  not), `GetBufferedInputStream`, `GetBufferlessInputStream` and no read at all give the app the same body and status
  as without it, and every case except bufferless is recorded in full, including chunked uploads of 27 bytes and
  256 KiB, read and unread.
- Not checked: full IIS, Web API 2 actions binding a JSON body (the read-only API has none; the probe's
  `GetBufferedInputStream` case approximates that path), and an app that installs its own request filter (the
  recorder wraps whatever filter is already there, so the two should chain).
- Repeated response headers are stored comma-joined, as `NameValueCollection` gives them (`X-Probe: one,two`). Fine for
  most headers; `Set-Cookie` is redacted anyway until the ADR 0010 header policy is built.
