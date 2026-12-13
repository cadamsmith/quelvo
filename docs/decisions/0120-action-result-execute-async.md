# 0120: A custom ActionResult's ExecuteResult goes async

Date: 2026-12-07

## Context

This is static-context slice 4 (ADR 0119). `Infrastructure/JsonNetResult.cs` is an MVC 5 `ActionResult` that
overrides `ExecuteResult(ControllerContext)`: it sets `response.ContentType = "application/json"` and calls
`response.Write(JsonConvert.SerializeObject(data, Settings))`. On ASP.NET Core:
- there is no `ControllerContext` overload to override (CS0115);
- `HttpResponse` has no `Write`;
- Kestrel refuses synchronous body writes by default. A synchronous `ExecuteResult(ActionContext)` that wrote through
  the body stream would compile, then throw on its first request.

The content type had to be checked, not assumed. The corpus CI records static-context's smoke session on Windows
(`quelvo-corpus` run 47767343673, artifact `replay-sign-in-static-context-app`). There, the legacy app answered
`/Bookings/Day`, the action that returns `JsonNetResult`, with `Content-Type: application/json; charset=utf-8`.
System.Web adds the charset once text is written through `Response.Write`. ASP.NET Core sends the content type as
set.

NuGetGallery has 7 more `ExecuteResult(ControllerContext)` overrides. They use `OutputStream`, `End()`, `Output`,
`base.ExecuteResult` or another result's `ExecuteResult`.

## Decision

- **A new `ICodemod`, `action-result-execute`**, after `mvc-api-moves`. It takes an `override void
  ExecuteResult(ControllerContext p)` in a class whose first base type is `ActionResult`, when every use of `p` is:
  - a null check;
  - `p.HttpContext.Response` (directly, or through a local set to it), used only to set `ContentType` or
    `StatusCode`, or to call `Write(x)` as a statement outside a lambda.
- **A method that writes** becomes `async Task ExecuteResultAsync(ActionContext p)`. Each `Write(x)` becomes
  `await ....WriteAsync(x)`, and the file gets `using System.Threading.Tasks;` and `using Microsoft.AspNetCore.Http;`.
  - Its content type must be set from string literals. Each literal without a charset gets `; charset=utf-8`, as
    the legacy app sent it.
  - A method that writes without a literal content type is left.
- **A method that only sets the status or content type** becomes `void ExecuteResult(ActionContext p)`, still
  synchronous: it writes nothing.
- **Anything else is left**, failing to compile: a class deriving from another result, or other response members.
  `ICodemod` has no notes, so the build error is the signal.

## Consequences

- `quelvo eval --baseline` against the ADR 0119 baseline: 0 regressions and 1 better. static-context goes from 18
  errors to 17 (the CS0115). The corpus total goes from 172 to 171, and the baseline is regenerated.
- The unmasked static-context build (hand stubs as in ADR 0117, now without the `JsonNetResult` one) goes from 22
  errors to 21.
- A scratch ASP.NET Core app serving the migrated `JsonNetResult` answered 200 with
  `Content-Type: application/json; charset=utf-8` and a camelCase, ISO-date body, with no synchronous-IO exception.
- Wide tier:
  - NuGetGallery: `action-result-execute` applies to 7 files and changes none.
  - Synthetic: it changes 1 file (static-context). `non-controller` applies to one file fewer in the pipeline (61
    to 60), because `JsonNetResult` no longer contains "Controller".
  - Every other count is unchanged in all three trees, and all pass.
- `docs/architecture.md` counts 32 codemods.
