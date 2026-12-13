# 0097: Request and response members with an exact ASP.NET Core match move, in libraries

Date: 2026-12-07

## Context

This is the fifth slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 to 0096). The module had 5
errors:
- 3 are in `PlatformModule`: the `IHttpModule`, `HttpApplication` and `System.Web.Security`.
- 2 are `HttpRequest` parameters, in `SignOnClient.ServiceUrl` and `PlatformModule.IsAjax`, which nothing imported on
  .NET 10.

The unmasked build of ADR 0096 (`PlatformModule.cs` deleted, `ServiceUrl` stubbed) showed the next layer: 5
request-member errors.
- `RawUrl`
- `Url`
- `ApplicationPath`
- `UserHostAddress`
- `Split` on the `StringValues` that `Headers[...]` now returns

## Decision

- **A new project codemod, `aspnetcore-request-members`,** runs after `httpcontext-current-accessor`, on the same
  projects: `Microsoft.NET.Sdk` with `Microsoft.AspNetCore.App`.
- **Which receivers count.** Rewrites apply only to receivers the syntax shows are ASP.NET Core's:
  - A context is `CurrentHttpContext.Value`, or a parameter or local declared `HttpContext` or set from one.
  - A request is `context.Request`, or a parameter or local declared `HttpRequest` or set from one.
  - `HttpContextBase` (System.Web.Abstractions) does not count. Neither does an implicitly typed lambda parameter, such
    as NuGetGallery's mock setups `c => c.Request.Url`. Rewriting those would change what a mock sets up.
- **The rewrites:**
  - `Url` → `new Uri(request.GetEncodedUrl())`
  - `RawUrl` → `request.GetEncodedPathAndQuery()`
  - `ApplicationPath` → `(request.PathBase.HasValue ? request.PathBase.Value : "/")`. System.Web gave `"/"` at the root,
    and `SignOutLink` appends to it.
  - `QueryString[key]` → `Query[key]`.
  - `(string)` is added to a `Query[key]` or `Headers[key]` read used as text: a member called on it, or a `var`. That
    keeps `NameValueCollection`'s meaning: null when missing, and comma-joined when repeated.
  - `UserHostAddress` → `request.HttpContext.Connection.RemoteIpAddress?.ToString()`, with a note: Kestrel can give
    `::ffff:a.b.c.d`.
  - `Response.HeadersWritten` → `HasStarted`.
- **Usings:**
  - `using Microsoft.AspNetCore.Http;` goes in a file that names `HttpContext`, `HttpRequest` or `HttpResponse` as a
    type. On .NET 10, `System.Web` has only `HttpUtility`, so the names cannot clash.
  - `new HttpContext(...)` does not count. NuGetGallery's tests build a System.Web fake that way, and ASP.NET Core has
    no such constructor.
  - `Microsoft.AspNetCore.Http.Extensions` and `System` are added where a rewrite needs them.
- **Left to fail to compile:** everything without an exact match. That includes `ServerVariables`, `Form` as a
  collection, `Cookies`, and members reached through `HttpApplication`. `PlatformModule`'s
  `((HttpApplication)sender).Context` is not a known context, so its members wait for the module-to-middleware slice.

## Consequences

- `quelvo eval --baseline` against the ADR 0096 baseline: 0 regressions and 1 better. The total goes from 209 to 207.
  - `synthetic-platform-module` goes from 5 errors to 3. Both `HttpRequest` errors are gone and nothing new was
    reported.
  - All 3 left are in `PlatformModule`: `IHttpModule`, `HttpApplication` and `System.Web.Security`.
- In the unmasked build, the count goes from 9 to 4: `HtmlString` ×3 in `PlatformLayout` and `HttpException` in
  `PlatformUser`. Those are the next slice, with the `IHttpModule`.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes the platform module, with 1 note (`UserHostAddress` in `PlatformUser`).
  - Chained, NuGetGallery has 4 applicable and changes none. Its request code is on `HttpContextBase` or in mock
    setups.
  - With each codemod alone it applies to nothing.
- Correction, 2026-12-07 (ADR 0100): the Decision above first listed `Redirect(url, false)` as failing to compile. It
  compiles: ASP.NET Core has `Redirect(string, bool permanent)`. `(url, false)` is still a 302, but `(url, true)`
  silently becomes a permanent 301, where System.Web's `true` meant "end the response". No library on the shared
  framework in the corpus calls it with `true`.
- Since ADR 0227 (2026-12-13), the codemods run in web projects too, and a controller's own `Request`/`Response` and an MVC context's `HttpContext` count as receivers.
