# 0098: `IHtmlString` becomes `IHtmlContent` in libraries

Date: 2026-12-07

## Context

This is the sixth slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 to 0097). In the unmasked build
(`PlatformModule.cs` deleted), 4 errors were left: `HtmlString` ×3 in `PlatformLayout` and `HttpException` in
`PlatformUser`.
- `PlatformLayout.Header()`, `Footer()` and `SignOutLink(...)` return `IHtmlString`.
- They are what the apps' layouts call: `@PlatformLayout.Header()`.
- The `CS7069` errors in `synthetic-fenwick-assets` and `-permits` (ADR 0084) are those calls into the net48 package.

ASP.NET Core's equivalent is `Microsoft.AspNetCore.Html`, which is in the shared framework the library now references
(ADR 0095).
- Razor writes an `IHtmlContent` without encoding it, as MVC 5 did an `IHtmlString`.
- `HtmlString` has the same name and a `string` constructor there.

## Decision

- **A new project codemod, `ihtmlstring-to-ihtmlcontent`,** runs after `aspnetcore-request-members`, on the same
  projects: `Microsoft.NET.Sdk` with `Microsoft.AspNetCore.App`.
  - `IHtmlString` becomes `IHtmlContent`.
  - `HtmlString` keeps its name.
  - `System.Web.IHtmlString` and `System.Web.HtmlString`, written out, lose their namespace.
  - The file gets `using Microsoft.AspNetCore.Html;`.
- **Left alone:**
  - `ToHtmlString()`. `IHtmlContent` has none, and `HtmlString.Value` or writing to a `TextWriter` is a choice. The call
    fails to compile.
  - A member that only shares the name.
  - A project that declares its own `IHtmlString` or `HtmlString` type.

## Consequences

- `quelvo eval --baseline` against the ADR 0097 baseline: 0 regressions and no error changes. The module's 3 errors
  are still `PlatformModule`'s declaration errors. The baseline is regenerated for the module's step count (8 to 9).
- In the unmasked build, the count goes from 4 to 1: `HttpException` in `PlatformUser.RequireRole`. With the
  `IHttpModule`, it is all that stands between the module and a build.
- The apps' `IHtmlString` errors stay until they consume the ported package. That is the owner's later decision.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes the platform module.
  - Chained, NuGetGallery changes `NuGetGallery.Facts`, a test project. It builds `new HtmlString(...)` for
    NuGetGallery.Services types that are not ported, so its tests still will not compile until those are.
  - With each codemod alone it applies to nothing.
