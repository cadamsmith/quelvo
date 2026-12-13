# 0227: Request and response members move in web projects too, through controllers and MVC contexts

Date: 2026-12-13

## Context

`request-members` and `response-members` (ADR 0097) rewrite System.Web request and response members that have an
exact ASP.NET Core match. They ran on class libraries only. In a web project they ran only in files that read
`CurrentHttpContext.Value` (ADR 0113), on the grounds that "the rest of a web project is the other codemods'".

No other codemod took that work on. In a controller, `Request.IsAuthenticated`, `Response.AddHeader(...)` and
`filterContext.HttpContext.Response.Clear()` stayed as they were and failed to compile. Bonobo Git Server, which the
owner chose to get building end to end (#37), had about 33 such errors in its web project.

The receivers (`AspNetCoreReceivers`) did not know a controller's own `Request`, `Response` and `HttpContext`, or an
MVC filter context's `HttpContext`. In those places the types come from the base class, not from a declaration in the
file.

## Decision

- **Both codemods run on the whole web project**, not only on files that read the accessor.
- **A controller's own properties are receivers.** A bare or `this.`-qualified `Request`, `Response` and `HttpContext`,
  and `ControllerContext.HttpContext`, count in the project's MVC controllers. Those are the classes whose base chain,
  through the project's own classes, reaches `Controller` or `ControllerBase`. Two cases are left:
  - A chain that reaches `ApiController`, or a base from a package (`UmbracoApiController`, `ODataController`). There
    `Request` is an `HttpRequestMessage`, and `web-api2-controller` handles it.
  - A parameter or local named `Request`.
- **An MVC context's `HttpContext` is a context.** `ActionExecutingContext`, `ExceptionContext`,
  `AuthorizationFilterContext`, `ViewContext` and the like, declared in the member, count. Their `HttpContext` is
  ASP.NET Core's once `mvc-api-moves` runs.
- **New request members:**
  - `IsAuthenticated` becomes `HttpContext.User.Identity?.IsAuthenticated == true`.
  - `IsLocal` becomes a loopback-or-same-address check on the connection.
  - `InputStream`, `GetBufferlessInputStream()` and `GetBufferedInputStream()` become `Body`. The two calls get a note
    on the request size limit.
- **New response members:**
  - `Clear()` stays. It is an extension method in `Microsoft.AspNetCore.Http`, and the using is added.
  - `StatusDescription` becomes the response feature's `ReasonPhrase`.
  - `TrySkipIisCustomErrors = x;` and `BufferOutput = false;` are removed. The first is IIS only, and the second is
    already the default.
  - `AppendToLog(s);` is removed, with a note.
- **Property-style members are skipped when called.** Web API's `Request.IsLocal()` is an extension method, so a member
  read the codemod rewrites (`IsLocal`, `Url`, `ApplicationPath`, ...) is never one that is called.

## Consequences

- ADR 0097's "in libraries" and ADR 0113's "the rest of a web project is the other codemods'" no longer hold for these
  two codemods.
- `request-members` runs before `web-api2-controller`. A Web API controller is still an `ApiController` when it runs, so
  it is left, as before.
- A project controller whose base comes from a package (an MVC base from a CMS, say) is not recognised, so its members
  are left to the build → fix loop.
- Eval, 2026-12-13: every corpus entry that fails has fewer hidden errors, and none has more.

  | Entry | Hidden errors before | After |
  |---|---|---|
  | Bonobo | 157 | 126 |
  | NuGet Gallery | 2,114 | 2,087 |
  | SmartStore | 11,969 | 11,946 |
  | Orchard | 17,906 | 17,888 |
  | BlogEngine | 1,678 | 1,671 |
  | Umbraco | 4,134 | 4,128 |
  | Chiro | 399 | 395 |
  | YAFNET | 5,061 | 5,060 |

  - The bar drops from 198 causes and 7,611 errors to 191 and 7,486.
  - No regressions.
  - No new error names a rewritten shape (`ReasonPhrase`, `IsLoopback`, `PathBase`, ...).
