# 0104: A status description is dropped from `HttpStatusCodeResult`

Date: 2026-12-07

## Context

`mvc-api-moves` already rewrites `new HttpStatusCodeResult(code)`. It deliberately left the two-argument form,
`(code, description)`, to fail to compile. That form is the second slice toward building `synthetic-fat-controller`
(ADR 0103): `TechniciansController.Index` returns `new HttpStatusCodeResult(403, "Supervisors only.")`.

In MVC 5, the description became the response's reason phrase (`HTTP/1.1 403 Supervisors only.`), not its body.
ASP.NET Core has no result that sets a reason phrase. `StatusCode(code, value)` writes `value` as the body, which
changes what clients see. HTTP/2 has no reason phrase at all.

Of the corpus's 104 `new HttpStatusCodeResult(...)` calls, 23 have a description, none of them in tests. The
descriptions seen are literals, interpolated strings, `string.Format` calls and resource members.

## Decision

- **`new HttpStatusCodeResult(code, description)` is rewritten like the one-argument form, and the description is
  dropped.**
  - In a controller, `HttpStatusCode.BadRequest` with a description gives `BadRequest()`, and `403` gives
    `StatusCode(403)`.
  - Elsewhere it gives `new StatusCodeResult(...)`.
  - ASP.NET Core sends the standard reason phrase, or none over HTTP/2.
- **The description goes only when it is plain text:** a literal, an interpolated string, a member such as a resource,
  or `string.Format`. A call that could do something else, such as `Describe(id)`, stays and fails to compile.
- **No note.** `mvc-api-moves` works on one file and cannot attach notes. The exception-message recipe gets a Gotcha for
  clients that read the phrase.
- `HttpNotFound(description)` stays as it was. Its ASP.NET Core counterpart, `NotFound(value)`, writes a body.

## Consequences

- `quelvo eval --baseline` against the ADR 0103 baseline: 0 regressions and no change. Fat-controller's
  `ChildActionOnly` errors still mask everything else.
- The unmasked fat-controller build (migrated with `--package Tidewater.Platform=3.0.0`, `[ChildActionOnly]` removed
  by hand) goes from 10 errors to 9. `HttpStatusCodeResult` in `TechniciansController` is gone. Left:
  - `Html.Action`
  - `Server` ×2
  - `Session` ×3
  - `Request` in a view ×3
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes with the same counts. The projects that gain
  rewrites were already changed by `mvc-api-moves`.
