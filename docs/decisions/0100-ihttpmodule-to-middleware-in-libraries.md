# 0100: An `IHttpModule` in a library becomes middleware of the same name

Date: 2026-12-07

## Context

This is the eighth slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 to 0099). Once ADR 0099 had
merged, the module built with `PlatformModule.cs` deleted. Its 3 eval errors were all in `PlatformModule`, an
`IHttpModule`:
- `IHttpModule`
- `HttpApplication`
- `System.Web.Security`

`PlatformModule` does four things:
- It signs users on in `AuthenticateRequest`, with `FormsAuthentication`, a redirect, and `CompleteRequest()`.
- It sets roles in `PostAuthenticateRequest`.
- It stamps a header in `EndRequest`.
- It reports errors in `Error`.

There are 3 `IHttpModule`s in the corpus: this one, NuGetGallery's `CookieComplianceHttpModule` (in the web project)
and `AsyncFileUploadModule` (in `NuGetGallery.Services`, not on the shared framework yet).

## Decision

- **A new project codemod, `ihttpmodule-to-middleware`.**
  - It runs after `aspnetcore-framework-reference` and before `aspnetcore-request-members`. Request-members then sees
    the handlers' contexts as ASP.NET Core's and moves their members: `Query`, `GetEncodedUrl`, `HasStarted`.
  - It applies to libraries with `Microsoft.NET.Sdk` and `Microsoft.AspNetCore.App`.
- **The rewrite is in place.** The class keeps its name, so each app's Web.config `<modules>` entry maps to
  `app.UseMiddleware<TheModule>()`.
  - `IHttpModule` leaves the base list.
  - `Init` becomes a `RequestDelegate next` field, a constructor, and `InvokeAsync(HttpContext context)`.
  - `Dispose`, which must be empty, goes.
- **`InvokeAsync` runs the subscribed handlers:**
  - EndRequest and PreSendRequestHeaders run in `Response.OnStarting`, registered first. A request ended early still
    gets them, as System.Web ran `EndRequest` after `CompleteRequest`.
  - BeginRequest, AuthenticateRequest, PostAuthenticateRequest, AuthorizeRequest and PostAuthorizeRequest run in
    System.Web's order, whatever order `Init` subscribed them in, and then `next`.
  - Error handlers run in a `catch` around all of that, which rethrows. System.Web also raised `Error` for exceptions
    thrown in module events.
- **Handlers:**
  - `(object sender, EventArgs e)` becomes `(HttpContext x)`. `x` is the name of the deleted
    `var x = ((HttpApplication)sender).Context;`.
  - Error handlers also get `Exception exception`, which replaces `x.Server.GetLastError()`.
- **`x.ApplicationInstance.CompleteRequest()`** becomes `CompleteRequest(x)`.
  - It sets an `Items` entry keyed by a private static object.
  - `InvokeAsync` then returns without running the later events or `next`.
  - As in System.Web, the handler itself goes on, so no control flow inside handlers is rewritten.
- **A note per module says:**
  - Register it after `UseAuthentication` and before `UseAuthorization`, inside any `UseExceptionHandler`.
  - Remove the `<modules>` entry.
  - `EndRequest` now runs as the response starts, so anything needing the finished response moves to
    `Response.OnCompleted`.
  - FormsAuthentication calls need the app's cookie authentication.
- **The module is left as it is, with a note naming the reason, when:**
  - `Init` does anything but `app.Event += Method;` with the class's own methods.
  - An event is outside those above (`LogRequest`, `AcquireRequestState`, ...).
  - `Dispose` does work, or the class has a constructor.
  - A handler is not one void `(object, EventArgs)` method, or is used outside `Init`.
  - A handler uses `sender` or `e` any other way, calls `Server.ClearError()`, or reads `GetLastError()` outside an
    Error handler.
- **Left to fail to compile:** what has no match. In `PlatformModule` that is `FormsAuthentication.SetAuthCookie` and
  `Response.SuppressFormsAuthenticationRedirect`. Signing in needs a cookie scheme that each app configures, and that
  is the owner's decision.
- **ADR 0097 is corrected in place.** `Response.Redirect(url, false)` compiles on ASP.NET Core, as
  `Redirect(string, bool permanent)`. `true` would silently become a 301. No library on the shared framework in the
  corpus passes `true`; the corpus's 3 calls with `true` are Web Forms pages. The httpmodules recipe gains Gotchas for
  this, `CompleteRequest` and `OnCompleted`.
- **ADR 0099's note** names `ExceptionHandlerOptions.StatusCodeSelector` as a `Func<Exception, int>`. It is now
  checked by compiling the lambda against the net10 ref pack.

## Consequences

- `quelvo eval --baseline` against the ADR 0099 baseline: 0 regressions and 1 better. The total goes from 207 to 205.
  - `synthetic-platform-module` goes from 3 errors to 1. Only `using System.Web.Security;` (CS0234) is left.
- With that using deleted by hand, the module has exactly 2 errors: `FormsAuthentication` and
  `SuppressFormsAuthenticationRedirect`. `context.User = new GenericPrincipal(...)` compiles, because
  `GenericPrincipal` is a `ClaimsPrincipal`.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes the platform module, with 1 note.
  - NuGetGallery changes nothing: neither of its modules is in a library on the shared framework.
  - With each codemod alone it applies to nothing.
- What remains for the platform package is the sign-in, and how the apps consume the ported package. Both are the
  owner's decisions.
