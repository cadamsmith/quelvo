# 0053: Replay runs an HTTP stub and an SMTP stub from a stubs file, and compares each request's calls

Date: 2026-11-29

## Context

Milestone 1 (#2) asks for "side-effect stubs for email and outbound HTTP". Until now `ISideEffectStub` existed with
only a `NoOp` implementation, and nothing ran one. The confidence report said so: "side effects outside HTTP and the
database ... were not compared" (ADR 0040).

What real apps call while they handle a request is listed in `docs/architecture.md` ("Hard technical problems"),
from profiling real legacy apps (#12):

- **Central services on every request,** often from a shared package: the user's roles, the page layout, an error
  log. The synthetic platform module in `quelvo-corpus` does all three with a blocking `WebClient`, plus a ticket check
  at a central sign-on server. Its README says this code has never run, because there is nothing to call.
- **Email:** error mail (ELMAH's `ErrorMailModule` is in the fat-controller app's `Web.config`), notifications.
- **Central sign-on (CAS-style),** common in the profiled apps. ADR 0038 left it to this item.

Two facts from the replay code shape the design:

- `HttpReplayRunner` runs the whole legacy pass, then the whole migrated pass, and sends one request at a time. So one
  stub on a fixed address can serve both apps in turn, and a call that arrives while a request is in flight belongs to
  that request.
- Replay does not follow redirects, and the recorder keeps query strings as they were (it scrubs named fields, not the
  query as a whole). A CAS ticket in a recorded `?ticket=` survives, and the app checks it with a server-to-server call.

## Decision

**`quelvo replay --stubs <file>`,** a JSON file kept with the app's replay script, like the accept and sign-in files:

```json
{
  "http": {
    "listen": "http://localhost:9101",
    "routes": [
      { "method": "GET",  "path": "/roles/applications/*/users/*", "contentType": "application/json",
        "body": "{ \"displayName\": \"Test Dispatcher\", \"roles\": [\"dispatcher\"] }" },
      { "method": "GET",  "path": "/layout/*", "contentType": "text/html", "bodyFile": "stubs/layout-header.html" },
      { "method": "GET",  "path": "/signon/validate", "contentType": "application/json",
        "body": "{ \"valid\": true, \"user\": \"dispatcher1\" }" },
      { "method": "POST", "path": "/errorlog", "status": 204 }
    ]
  },
  "smtp": { "listen": "localhost:2525" }
}
```

Hosts and data in a stubs file are invented test values, like everything else in a repo.

- **The person replaying points both apps at the stubs**, in each app's own configuration (`Web.config` for the legacy
  one, `appsettings.json` for the migrated one). Replay does not rewrite either app's settings. `listen` can be any
  address, so a legacy app on a separate Windows machine can reach a stub on the replaying one.
- **The HTTP stub** (`HttpStubServer`, Kestrel inside the CLI) answers from the first route whose method and path
  match. Paths ignore case, `*` matches any run of characters, and the query is not matched. A route has a status,
  optional headers and content type, and a `body` or a `bodyFile`.
- **A central sign-on server is one route:** the server-to-server ticket check answering a fixed success. The example
  is the synthetic platform module's (`/validate?ticket=...&service=...`, answering `{"valid": true, "user": ...}`); a
  real CAS server's `/serviceValidate` answers XML. The browser half of the sign-on (the redirect to the sign-on page
  and back) is not replayed as such; the recorded request that carries `?ticket=` is, and the stub validates it.
  - **One user per run.** Routes do not match on the query, so every ticket validates as the same user. Per-role
    coverage ("Coverage is per role" in `docs/architecture.md`) means one run per user with its own stubs file, or one
    roles route per user path, listed before the wildcard route.
  - **Still open:** a central sign-on app whose recording starts already signed in (ADR 0038's second case). It
    carries no ticket, and `--sign-in` only fills in login forms, so replay cannot sign it in yet.
- **The SMTP stub** (`SmtpStubServer`) accepts every mail and delivers none. It offers no STARTTLS and no AUTH, so a
  client that requires either fails, and the failure shows up as a difference.
- **What is compared:**
  - An HTTP call by method, path, query (each name and value decoded) and body. Form bodies become one decoded
    `name=value` per line, JSON is compacted with object members sorted, and other text has its line endings made
    `\n`. Headers are not compared: `WebClient` and `HttpClient` send different ones without meaning anything.
  - A mail by what it says: the envelope sender and recipients, the From, To, Cc, Reply-To and Subject headers, the
    decoded text and HTML bodies, and attachment names and types (parsed with MimeKit). Message-ID, Date, MIME
    boundaries and transfer encodings differ between .NET Framework's `SmtpClient` and its replacements without
    meaning anything, so they are left out.
- **Reads are not compared by default.** A route without `"compare"` compares writes (POST, PUT, DELETE and the rest)
  and not reads (GET, HEAD, OPTIONS). The legacy platform module caches roles in `HttpRuntime.Cache`; the migrated app
  may cache differently, or not at all, so the number of reads differs harmlessly. A route can set `"compare": true`
  or `false` to override. Reads still matter: the stub gives both apps the same answer, which is what makes their pages
  comparable.
- **Calls are labelled by pass and exchange.** The runner owns a `SideEffectLog` and tells it which target's pass and
  which exchange are running; the stubs only add calls. A call outside every exchange (during a sign-in, or after the
  last response) belongs to the pass. After its last response each pass waits until no call has come for one second,
  at most ten seconds, so a mail sent just after the response still counts in that pass.
- **Calls are compared per exchange, regardless of order.** Calls that match once normalized are paired first (a raw
  difference the normalizers remove is harmless), then calls with the same stub and description but different content
  (meaningful), and a call only one side made is meaningful. Diffs are fields `side-effect 1`, `side-effect 2` and so on,
  on the exchange, or on exchange `side-effects` for calls outside every exchange. The accept file (ADR 0035) can
  accept them like any other diff.
- **Secret-looking values are redacted before a call is logged.** Outbound calls are where an app's own credentials
  travel (`client_secret` on a token call, `?api_key=`), and the log goes into the result JSON, the output and CI logs.
  Query, form and JSON values whose names match the recorder's always-redacted rule (`ScrubPolicy.IsSecretName`,
  ADR 0023, now compiled into Replay too) are replaced with `[REDACTED]`. So a changed secret does not show up as a
  difference. Mail is not redacted: what a mail says is the thing compared, and a replay runs on test data.
- **The stub reads no configuration but the stubs file.** Its content root is the CLI's folder and it has no
  configuration sources, so an `appsettings.json` in the current folder or `ASPNETCORE_URLS` cannot move it.
- **A call no route answers makes the result not clean.** It gets a 404 and is listed under "UNANSWERED STUB CALLS".
  If both apps got the same made-up failure they would compare as equal, and that proves nothing. This follows the
  same reasoning as failed sign-ins (ADR 0038).
- **The result JSON** gains `sideEffectsCompared`, `sideEffectsUnmatched` and `sideEffects` (every call). Older result
  files load with no calls and `sideEffectsCompared` false. The confidence report has a row for calls to other services
  and email, and its limits say the comparison only covers what the stubs file covers.

`NoOpSideEffectStub` and the old `CapturedCalls` list are removed; nothing used them.

## Consequences

- An app whose request-time calls go to a few HTTP services and an SMTP server can now be replayed without the real
  services, and what it sent them is evidence in the report. It is the first step towards the fat-controller app and
  the platform module running at all.
- **Not yet run against a real app.** It is tested with fake apps that call real stub servers over sockets. The proof
  is a `quelvo-corpus` follow-up: the fat-controller app with the platform module, legacy against legacy and then
  against a migrated copy, with a stubs file for its four services and ELMAH mail.
- Writing the stubs file is manual: someone reads the app's configuration and finds what it calls. An unanswered call
  makes the run not clean, which points at what is missing. Recording the legacy app's outbound calls to generate the
  file is a possible later step.
- Calls an app makes from a background thread after a response can land in the next exchange's window and show up as
  a difference in two exchanges. The settle wait covers the last exchange of a pass only. ELMAH's error mail is such a
  call when `async="true"`, as in the fat-controller app's `Web.config`: a replay setup sets it to `false`.
- Not covered: payments (an HTTP route can stand in for a payment API, but nothing models a provider's callbacks),
  files written to disk, generated documents compared by content, directories and multi-factor providers, key vaults
  and token-based database sign-in. The architecture's list of hard problems still applies to them.
- Mail clients that use a pickup directory (`SpecifiedPickupDirectory`) instead of SMTP are not seen. Pointing the
  app at the SMTP stub is part of setting up a replay.
