# 0054: `quelvo stubs` runs the stubs on their own for recording, and a target's URL-encoded origin is noise

Date: 2026-11-29

Follows [0053](0053-replay-side-effect-stubs.md). Amends [0033](0033-target-origin-normalizer.md).

## Context

Running the fat-controller app in `quelvo-corpus` with its platform package switched on, for the first replay with
stubs, turned up two gaps:

- **Recording needs the stand-ins too.** With the platform on, the app cannot sign anyone in, look up roles or render
  its layout without the sign-on, roles and layout services. Only `quelvo replay` started the stubs. A consultant has the
  same problem when recording on a staging server that lacks the services a production app calls. A separate stand-in
  for recording could answer differently from the one replay uses.
- **A return URL holds the target's origin URL-encoded.** The platform layout's sign-out link is
  `.../logout?service=http%3a%2f%2flocalhost%3a8085%2f`. ADR 0033 replaced each target's plain and JSON-escaped
  origin, not this form, so every page with the layout would differ between two copies of the same app.

## Decision

- **`quelvo stubs <file>`** starts the stubs of a stubs file, prints where each one listens and then `Stubs ready.`,
  prints each call as it arrives (`UNANSWERED` before a call no route answered), and runs until stopped. It takes the
  same file as `replay --stubs`, so the app gets the same answers while it is recorded as while it is replayed. It
  compares nothing and its exit code says nothing about the calls.
- **A target's own origin is also replaced in its URL-encoded form:** `%3A` for the colons and `%2F%2F` for the
  slashes, in any case. As before, only each target's own origin, and not when more host or port follows.
- **The SMTP stub on `localhost` listens on `::1` as well as `127.0.0.1`,** because .NET Framework's `SmtpClient` may
  try IPv6 first.

## Consequences

- A legacy app whose services do not exist can be recorded and replayed with one stubs file.
- In CI the command must be run from the built DLL (`dotnet Quelvo.Cli.dll stubs ...`), not with `dotnet run`, which
  leaves a child process holding the ports when the parent is killed.
- Percent-encoding case outside the origin (`%2f` against `%2F` in the rest of a URL) still shows up as a difference.
  ASP.NET Core encodes in upper case where `HttpUtility.UrlEncode` used lower case, so a migrated app can differ there
  for no reason. Normalizing it is left to the normalizers item in #2.
