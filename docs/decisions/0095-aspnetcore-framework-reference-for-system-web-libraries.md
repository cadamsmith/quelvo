# 0095: Libraries built on `System.Web` get ASP.NET Core's framework reference

Date: 2026-12-07

## Context

This is the third slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 and 0094). After
`sdk-style-conversion` and `tfm-bump`, the module is a `Microsoft.NET.Sdk` project on `net10.0` that still lists
`<Reference Include="System.Web" />`. The 10.0.6 reference pack has a `System.Web.dll` facade, next to
`System.Web.HttpUtility.dll`, that forwards only `HttpUtility`. The SDK references that facade by itself. The explicit
`<Reference>` does not resolve: the build warns `MSB3245`. (Corrected in ADR 0096; this said the reference resolved.)

The module's remaining code works with the request pipeline. On .NET 10, every type it needs is in ASP.NET Core's
shared framework:
- `PlatformLayout` returns `IHtmlString`. The match is `IHtmlContent`, in `Microsoft.AspNetCore.Html.Abstractions`.
- `PlatformModule` and `SignOnClient` take an `HttpRequest`.
- `PlatformUser` reads `HttpContext.Current`.

The Web SDK references that shared framework by itself, but a class library has to ask for it. Any rewrite of these
types therefore needs the framework reference first. `server-mappath` (ADR 0046) already notes the same need for
`IWebHostEnvironment` in a project that is not a web project.

## Decision

- **A new project codemod, `aspnetcore-framework-reference`,** runs after `binary-formatter-compat`. It adds
  `<FrameworkReference Include="Microsoft.AspNetCore.App" />` in its own `ItemGroup`, before the first `ItemGroup` or
  before `</Project>`. It applies only when all of these hold:
  - The project is SDK-style on `Microsoft.NET.Sdk`, not the Web SDK.
  - It has one `net5.0`-or-later `TargetFramework`.
  - It still references `System.Web`.
  - It does not reference the framework already.
  - Its own C# code names a pipeline type outside a using: `HttpContext`, `HttpRequest` or `HttpResponse` (and their
    `Base` forms), `HttpContextWrapper`, `HttpCookie`, `IHttpModule`, `IHttpHandler`, `HttpApplication`,
    `IHtmlString` or `HtmlString`.
- A library that only calls `HttpUtility` is left. The facade covers it, and ASP.NET Core would be a dependency the
  library does not need.
- It does not touch code, and it does not remove `<Reference>` items. A bare framework reference that does not resolve
  is a build warning, not an error, and cleaning those up is a separate decision.

## Consequences

- `quelvo eval --baseline` against the ADR 0094 baseline: 0 regressions and no error changes. The total stays at 209.
  This is expected:
  - The pipeline types are still referenced through `System.Web`, so they fail to compile as before.
  - The slice is groundwork for the rewrites that move them to `Microsoft.AspNetCore.Http` and `IHtmlContent`.
  - Only `synthetic-platform-module`'s step count changes (5 to 6). The baseline is regenerated for it.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes 1 project: the platform module.
  - Chained, NuGetGallery changes 4: `NuGetGallery.Core`, `VerifyMicrosoftPackage` and the test projects
    `NuGetGallery.Core.Facts` and `NuGetGallery.Facts`. The web project `NuGetGallery` is left, because the Web SDK
    covers it.
  - With each codemod alone it applies to nothing, because no project is SDK-style yet.
