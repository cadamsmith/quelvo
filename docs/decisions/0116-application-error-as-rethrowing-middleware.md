# 0116: Application_Error is a middleware that catches and rethrows

Date: 2026-12-07

## Context

This is read-only-api slice 4 (ADR 0115). After slice 3, read-only-api had 1 error: `Global.asax.cs` still derived
from `HttpApplication`. `global-asax-program` keeps the global class unless every member left is a request event it
can make middleware (ADR 0080), and `Application_Error` was not one.

Three synthetic corpus apps have an `Application_Error`, read-only-api, static-context and webforms. All three only
log:
- read-only-api: `var error = Server.GetLastError(); if (error != null) Trace.TraceError(..., Request.RawUrl, error);`
- static-context: the same, guarded by `HttpContext.Current != null`.

The owner chose a catch-and-rethrow middleware, first in the pipeline, over a Web API-only exception or a note (owner
answer, 2026-12-07).

## Decision

- **`Application_Error` is the third request event.** When the global class can become a static class (ADR 0080), it
  becomes `public static async Task Application_Error(HttpContext context, RequestDelegate next)`:
  `try { await next(context); } catch (Exception exception) { body; throw; }`.
  - The exception's name is the first of `exception`, `unhandled`, `lastError` that the body does not declare.
- **In the body:**
  - `Server.GetLastError()` → the caught exception;
  - `Request.RawUrl` → `context.Request.GetEncodedPathAndQuery()`;
  - `Request.Url` → `new Uri(context.Request.GetEncodedUrl())`;
  - `HttpContext.Current` → `context`.
  - Everything else must pass ADR 0080's handler checks. So `Server.ClearError()`, `Response`, `sender` and `e`, and
    instance members leave the events in the class, with a note. Clearing the error or writing a response would
    change what the client got, and the middleware always rethrows.
- **`app.Use(Global.Application_Error)` goes first in `Program.cs`**, before `Application_BeginRequest`, whose
  exceptions it also saw.
- **A note** says the middleware no longer sees 404s: System.Web raised an `HttpException` for an unknown URL, and
  ASP.NET Core answers 404 without one. In a Web API project, it adds that the middleware now also sees exceptions
  from Web API controllers, which Web API turned into 500s before they reached `Application_Error`. The owner accepted
  that difference.

## Consequences

- `quelvo eval --baseline` against the ADR 0115 baseline: 0 regressions and 1 better. **`synthetic-read-only-api`
  builds** (1 error → 0). 8 of the 10 entries build, the corpus total goes from 179 to 178, and the baseline is
  regenerated.
- A scratch run of the migrated read-only-api (no hand changes; a console trace listener added to see the logs):
  - `api/health` answered 200 with nothing logged;
  - `api/health/database?x=1` (no connection string) logged the exception filter's trace, then
    `Unhandled error for /api/health/database?x=1: ...` from the middleware, and answered 500 as the server's
    unhandled exception;
  - `api/nope` answered 404 with nothing logged.
- static-context's global class is still left whatever its `Application_Error` does: `Application_Start` builds an
  Autofac container inline, which `global-asax-program` does not move. webforms' `Global.asax` is left by
  design (ADR 0012).
- Wide tier: counts are unchanged for all three trees, and all pass.
- An `Application_Error` that sets a status or redirects is not translated. Use `UseExceptionHandler`, as the recipe
  says.
