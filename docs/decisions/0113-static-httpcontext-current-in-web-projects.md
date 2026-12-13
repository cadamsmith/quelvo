# 0113: HttpContext.Current in a web project's static code reads the accessor holder

Date: 2026-12-07

## Context

The owner chose `synthetic-read-only-api` as the next entry to make build (owner answer, 2026-12-07). The eval shows 9
errors, all from Web API 2 wiring:
- `Global.asax`;
- `WebApiConfig`;
- two `AreaRegistration` classes that only call `MapHttpRoute`;
- an `ExceptionFilterAttribute`.

An unmasked build, with those five files removed by hand, showed 1 more error behind them. `Infrastructure/RequestHeaders.cs`
is a static class that controllers call, and it reads `HttpContext.Current.Request.Headers[name]`.

Nothing covered it:
- `httpcontext-current-accessor` (ADR 0096) applied to class libraries only, on the grounds that "web projects can inject";
- `httpcontext-current-captured` (ADR 0110) leaves static classes;
- a static class has no instance to inject into.

The same shape is in `synthetic-static-context`: static `CurrentUser`, `Flash` and `ActivityLog`.

## Decision

- **`httpcontext-current-accessor` applies to `Microsoft.NET.Sdk.Web` projects too.** There it rewrites only reads in
  static code: a static member, or anything in a static class. Instance code can inject, and controllers have
  `HttpContext`.
  - It leaves `HttpContext.Current.Server` and `.Cache`, also behind `?.`. `server-mappath`, `mvc-api-moves` and
    `httpruntime-cache-to-memorycache` translate those as they are. A first version took them, and the four fenwick
    apps' `ExportFiles` stopped building.
- **One holder per name.** A web project that references a library that has a `CurrentHttpContext`, or that this
  codemod gives one, uses that library's holder (with a `using`) rather than writing its own.
  - In NuGetGallery, the web project and `NuGetGallery.Core` would otherwise both declare
    `NuGetGallery.CurrentHttpContext`. The web project's copy would hide the library's, which could then never be
    configured.
- **`aspnetcore-request-members` (ADR 0097) follows it**, in a web project only in files that read
  `CurrentHttpContext.Value`. So `var value = CurrentHttpContext.Value.Request.Headers[name]` gets `(string)`, as it
  does in a library: null when missing, comma-joined when repeated.
- **`global-asax-program` sets every holder up** when it writes `Program.cs`, the project's own and those of the
  libraries it references:
  - `builder.Services.AddHttpContextAccessor();` before `builder.Build()`;
  - `X.CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());` right after it.
  - This also does what ADR 0096's note asked of each app, for apps whose `Program.cs` the codemod writes.
- **The web project's note** names the files and the two lines, in case `Program.cs` is not generated.

## Consequences

- `quelvo eval --baseline` against the ADR 0112 baseline: 0 regressions, 0 better. Every entry's errors are unchanged;
  read-only-api and static-context each run 2 more steps. The total stays 187, and the baseline is regenerated for the
  step counts.
- read-only-api's gain is masked by its Web API wiring. Unmasked, with the same five files removed by hand, it builds
  with 0 errors.
- A scratch run of that unmasked app, with a probe action calling `RequestHeaders.GetCode(RequestHeaders.Origin)`:
  - header `"  rtm "` gave `RTM`, and no header gave null;
  - the generated `Configure` line ran at startup.
- Wide tier (its columns count projects), all three pass.
  - **NuGetGallery:** the accessor applies to 1 more project, the web project, and changes it. Its 3 changed files are
    `OwinStartup`, `GravatarHelper` and `ExternalSearchService`, and they share `NuGetGallery.Core`'s holder.
    `aspnetcore-request-members` applies to it too and changes 1 file, `ExternalSearchService` (`Request.Url`).
  - **synthetic:** the accessor applies to the 6 web projects with `HttpContext.Current` and changes 2 of them
    (read-only-api, static-context). The fenwick apps' only static reads are `.Server`.
  - **synthetic, `aspnetcore-request-members`:** it now applies to and changes 3 projects, up from 1: the same 2 web projects.
  - **eShopModernizing:** the accessor applies to its web projects and changes nothing: their reads are in instance code.
- Main's build and this one migrated static-context, read-only-api and NuGetGallery. The trees differ only in the
  rewritten reads, their `(string)` cast and request members, usings, the holder files, and the `Program.cs` lines.
- Still left:
  - **read-only-api:** the Web API wiring (the next slices).
  - **static-context:** `CurrentUser` and `Flash` now read `CurrentHttpContext.Value.Session[...]`, which
    `session-typed-access` does not match yet.
- Since ADR 0227 (2026-12-13), `aspnetcore-request-members` runs on the whole web project, not only on files that read `CurrentHttpContext.Value`.
- Since ADR 0228 (2026-12-13), `httpcontext-current-accessor` also rewrites a web project's instance code, except in controllers and the application class.
