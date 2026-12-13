# 0023: The recorder redacts every request input it has no rule for, and every secret it can name

Date: 2026-11-25

**Superseded in part by [0024](0024-pii-pattern-timeout-one-second.md):** the pattern timeout is 1 second, not 100 ms. The rest stands.

## Context

The "Scrubbing" item in issue #2 asks for scrubbing of cookies, auth headers, form fields and configurable PII patterns,
with session and user keys hashed. [ADR 0010](0010-recorder-header-policy.md) settled headers: redact unknown ones,
record the names dropped, per-app allow-list. It left query strings, form fields and JSON bodies for a later decision.
Today the recorder redacts five fixed headers and nothing else. It keeps text request bodies (JSON, XML) and the query
string in full, and withholds form posts entirely ([ADR 0019](0019-recording-files-and-body-capture.md)). Form-driven
apps (logins, MVC form posts, Web Forms postbacks) therefore cannot be replayed, and nothing may be recorded on customer
traffic yet.

What a recording is used for decides how much of it has to be kept. Replay (`IReplayRunner`) sends each recorded
**request** to the legacy and the migrated app and diffs the two **live** responses. Request values are replay inputs:
redacting one changes what is replayed. The recorded response is not what the diff compares against. It is reference
material, but it is the only way to check that replay reproduced the original: if the database reset or a stub is
wrong, the legacy and the migrated app can fail the same way and still match each other.

Secrets and personal data are different risks. A secret (a password, a token, an API key) grants access on its own and
is often not stored anywhere else in usable form. Personal data in a response is a slice of the app's database. Recorded
requests only replay against data that matches them, so replay restores a snapshot of the database the traffic was
recorded against. Whoever holds the recordings holds that snapshot too, and leaving response bodies out would reduce
the personal data they hold very little. Whether that database holds real personal data depends on where an engagement
records (a client's staging environment with masked data, or production). That is an owner decision, listed on issue #7.

The owner made two choices on 2026-11-25. Request fields default to redacted, as headers do, and response bodies are
recorded by default.

## Decision

### Request inputs: redacted unless allow-listed

- **One rule for every named input.** Header values, query-string parameters, `application/x-www-form-urlencoded` form
  fields and JSON body properties are kept only when their name is allow-listed. Every other value is replaced with
  `[REDACTED]`. Names are kept, so the request keeps its shape and replay can say which inputs it is missing.
- **Per-app allow-lists** in appSettings, read like `Quelvo.Recorder:Directory` ([ADR 0021](0021-recorder-configured-from-web-config.md)):
  `Quelvo.Recorder:KeepHeaders` for headers and `Quelvo.Recorder:KeepFields` for query, form and JSON names, each a
  comma-separated list matched without regard to case. A field name matches on the whole name or on its last
  segment, after the last `$`, `.` or `]`. So `ctl00$MainContent$Quantity` (Web Forms), `Items[0].Quantity` and
  `Customer.Address.City` (MVC model binding) match `Quantity` and `City`. A JSON property matches on its own name,
  at any depth. Each list is built with the app's owner and reviewed like code.
- **Always redacted, not overridable by an allow-list:**
  - the headers `Authorization`, `Proxy-Authorization`, `Cookie` and `Set-Cookie` (ADR 0010);
  - any field whose last segment, with `_` and `-` removed and without regard to case, **contains** `password`,
    `passwd`, `secret`, `token`, `apikey` or `credential`, or **is** `pwd`, `pin`, `ssn`, `cvv`, `cvc` or
    `cardnumber`. Short words match only as the whole segment, because inside a longer name they hit ordinary fields
    (`ssn` is in `BusinessName` and `ClassName`), and no allow-list could rescue those. `Secretary` still matches
    `secret`; an app with such a field needs a custom scrubber. The rule includes `__RequestVerificationToken`: a
    recorded antiforgery token is no use against another app instance, so replay has to fetch a fresh one per target
    anyway.
- **Always kept (built in):**
  - request headers `Accept`, `Accept-Charset`, `Accept-Encoding`, `Accept-Language`, `Cache-Control`,
    `Content-Encoding`, `Content-Length`, `Content-Type`, `Host`, `If-Match`, `If-Modified-Since`, `If-None-Match`,
    `If-Unmodified-Since`, `Pragma`, `Range`, `X-HTTP-Method-Override` and `X-Requested-With`. `Referer` and
    `User-Agent` are not on the list: a referrer carries another URL's query string, and a user agent helps identify
    a person;
  - the Web Forms fields `__EVENTTARGET`, `__EVENTARGUMENT`, `__LASTFOCUS` and `__VIEWSTATEGENERATOR`. They name
    controls and pages, not data.
- **ViewState and event validation follow the default.** `__VIEWSTATE` and `__EVENTVALIDATION` are often base64, not
  encrypted, and can hold page data, so they are redacted unless allow-listed. This assumes Web Forms replay loads the
  page on each target first and posts back with that target's own fields. The "Web Forms replay" item in issue #2
  decides that, and may reopen this point.
- **The path is kept.** Replay cannot run without it. Values inside it are only covered by the PII patterns below.

### Request bodies: scrubbed field by field, or not recorded

- **Form posts** (`application/x-www-form-urlencoded`) are parsed, scrubbed and written back in the same encoding, so
  replay can send them as they are. This replaces ADR 0019's rule that form posts are never recorded.
- **JSON bodies** are parsed by a small hand-written reader in `Capture/` (no dependencies, builds for `net48` and is
  compiled as linked source into the .NET 10 tests, like `RecordingJsonWriter`). String, number and boolean values
  under a property that is not allow-listed become the string `"[REDACTED]"`. Array items take the name of the property
  that holds the array, and a value with no property name (a top-level scalar, or an array at the top) is redacted.
  `null` is kept.
- **Fail closed.** A body the scrubber cannot parse is not recorded. Instead the exchange gets its length and a reason.
  That covers malformed JSON, a form or JSON body cut off by the size cap, and an encoding that does not decode.
- **Other request bodies** (multipart, XML, `text/plain` and anything else) are not recorded: length and reason only.
  An app whose important inputs arrive that way needs its own scrubber, decided when one turns up.

### Responses

- **Response headers** follow ADR 0010 with this built-in keep set: `Cache-Control`, `Content-Encoding`,
  `Content-Length`, `Content-Type`, `ETag`, `Expires`, `Last-Modified`, `Pragma` and `Vary`. `Location` is not on it,
  because a redirect can carry a query string. `Set-Cookie` is always redacted.
- **Response bodies are recorded by default**, with the PII patterns applied. Setting
  `Quelvo.Recorder:ResponseBodies` to `omit` leaves them out (length and reason only), for a client who asks.
- **JSON responses also get the always-redacted name rule**, so a login or token endpoint that returns
  `access_token` or `password` does not put it on disk. Only that rule applies; other properties are kept. A JSON
  response that cannot be parsed, including one cut off by the size cap, is not recorded (length and reason only),
  because a secret in it could not be found.

### PII patterns

- Patterns run over everything that is kept: the path, allow-listed header and field values, and response bodies.
  Each match becomes `[REDACTED:<pattern name>]`. They are a safety net for personal data, not the main protection:
  that comes from where an engagement records and how it handles the data (issue #7).
- Built in: `email`, and `card` (13 to 19 digits, spaces or dashes allowed, that pass the Luhn check). About one
  13-digit number in ten passes the Luhn check, so `card` also hits millisecond Unix timestamps, such as jQuery's
  `_=` cache-buster. That costs an allow-listed value, never a leak, and the pattern can be tightened if it gets in
  the way.
- Per app: one appSetting per pattern, `Quelvo.Recorder:PiiPattern:<name>`, whose value is a .NET regular expression.
- Every pattern runs with a match timeout of 100 ms. A timeout drops that body or value as if it could not be parsed.

### What was redacted

- Each request and response gets a `redacted` list of names, never values, with the kind of input:
  `header:X-Api-Key`, `query:token`, `form:Password`, `json:$.customer.email`, `pii:email`. Replay uses it to report
  "this request had a redacted input X" instead of an unexplained diff. This is the "redacted header names" field
  ADR 0010 promised, made general.
- **Format version 2.** Version-1 recordings exist only as quelvo-corpus CI artifacts and are not kept anywhere.
  `RecordingLoader` already rejects any version other than the current one, so it reads only version 2.

### Session and user keys

- `SessionKey` is HMAC-SHA256 of the ASP.NET session id and `UserKey` is HMAC-SHA256 of `User.Identity.Name`, both
  written as hex. Both are read from the live request before scrubbing, never from the recorded `Cookie` header, which
  is redacted. The session id comes from the session cookie (the configured `sessionState` cookie name), or from the
  response's `Set-Cookie` for a new session, because `HttpContext.Session` is often already released at `EndRequest`.
  The build settles the exact event. An unkeyed hash of a user name can be reversed by trying every name in a list,
  so the hash is keyed.
- The key comes from `Quelvo.Recorder:HashKey`. When that is not set, the module makes a random key per app domain.
  Keys then link requests only until the app restarts or recycles. The key is never written to a recording.

### Settings and failures

- A setting that cannot be applied (an invalid regular expression, a `HashKey` too short to use) switches the recorder
  off and traces why. A setting that fails to apply must never leave scrubbing weaker than intended. This follows
  ADR 0021, where a bad setting leaves the null sink in place.
- The scrubber runs before anything is written. If it throws, the exchange is dropped (ADR 0019).
- The scrubbing code lives in `Capture/` and does not use System.Web, so its tests run on .NET 10, as the body
  capture tests already do.

### Customer traffic

Recording real customer traffic is allowed once all of this is built and has been checked in quelvo-corpus CI with a
form post, a JSON post and a JSON response that carry a password, a token and an email address, and once the owner has
decided where engagements record and how their data is handled (issue #7). Per engagement, the allow-lists are agreed
with the app's owner, and a sample of recordings is reviewed with them before any recording leaves their environment.
Recordings never enter `quelvo` or `quelvo-corpus` (CLAUDE.md, hard rules).

## Consequences

- For secrets and request inputs, the safe behaviour needs no configuration. A forgotten name costs a replay that
  cannot run yet, never a leak.
- Response bodies keep whatever personal data the app shows, apart from what the patterns catch. That is accepted
  because the database snapshot replay needs holds the same data; how it is handled is decided on issue #7.
- Replay can check that the legacy app reproduced the recorded response (after the noise normalizers), which catches
  a wrong database reset or stub before the two apps are compared.
- Every form and JSON post needs its field names allow-listed before it replays. The `redacted` list shows which names
  are missing at record time, so building the list starts from real traffic. For a large app this is real work, and
  the assessment should allow time for it.
- Free text in an allow-listed field (a comment, a delivery note) is written as it is, apart from what the patterns
  catch. Owners are asked about such fields when the list is built.
- Replay has to fetch fresh antiforgery tokens, and for Web Forms fresh ViewState, per target. Both were needed anyway:
  recorded ones would not validate on the migrated app.
- quelvo-corpus CI (the #40 and #44 checks) breaks until it is updated. Its probe posts JSON and expects the request
  body back byte for byte. Its workflow has to allow-list the probe's field names in `Quelvo.Recorder:KeepFields`, and
  it gains the password, token and email checks above. Its response checks keep working: its large response is
  `text/plain`, not JSON, so the size cap does not omit it.
- Replay cannot send a recorded request unchanged: it recomputes `Content-Length` for a scrubbed body and sets `Host`
  for each target.
- Not covered: multipart uploads, XML and SOAP bodies, values inside path segments that no pattern matches, and an app
  that puts something sensitive in a header or field *name*. Each needs its own scrubber when an app needs it.
- ADR 0019 is superseded in part. Form posts are recorded, scrubbed.
