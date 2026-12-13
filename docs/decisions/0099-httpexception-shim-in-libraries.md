# 0099: Libraries get their own `HttpException`

Date: 2026-12-07

## Context

This is the seventh slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 to 0098). In the unmasked build
(`PlatformModule.cs` deleted), one error was left: `PlatformUser.RequireRole` throws `new HttpException(403, ...)`. In
System.Web, that set the response status. `PlatformModule` also catches `HttpException` and calls `GetHttpCode()`.

ASP.NET Core has no exact match.
- `BadHttpRequestException` takes `(message, statusCode)`, has no parameterless constructor, and means "bad request".
- NuGetGallery shows the other shapes in use: `new HttpException()` in tests, a class deriving from it in
  `NuGetGallery.Services`, and `catch (HttpException ex)` in controllers.
- ASP.NET Core does not set the response status from an unhandled exception's type.

## Decision

- **A new project codemod, `httpexception-shim`,** runs after `ihtmlstring-to-ihtmlcontent`, on libraries with
  `Microsoft.NET.Sdk` and `Microsoft.AspNetCore.App` that name `HttpException`.
  - The project gets `HttpException.cs` in its root namespace. It is a public, unsealed `HttpException : Exception`
    with System.Web's constructors `()`, `(string)`, `(string, Exception)`, `(int, string)` and
    `(int, string, Exception)`, and `GetHttpCode()`, which returns the code or 500.
  - Files outside the root namespace get `using` it.
  - A note says that an unhandled `HttpException(403)` is now a 500 unless each app maps it, and names
    `ExceptionHandlerOptions.StatusCodeSelector` (checked in the net10 ref pack).
- **Assumption, following the owner's choice in ADR 0096:** keeping the library's public shape matters more than
  removing the type. The same reasoning gave `CurrentHttpContext`.
- **Left alone:**
  - Test projects (an `xunit*`, `NUnit*`, `MSTest*` or `Microsoft.NET.Test.Sdk` package). They reference the library
    under test, often in the same root namespace, and a second `NuGetGallery.HttpException` would conflict with
    NuGetGallery.Core's.
  - A project that already declares an `HttpException` (with a note).
  - Members the class does not have (`GetHtmlErrorMessage`, `WebEventCode`, ...), and `System.Web.HttpException`
    written out. They fail to compile.
- The codemod recognizes its own file by the "(ADR 0099)" text in it, so a second run changes nothing.

## Consequences

- `quelvo eval --baseline` against the ADR 0098 baseline: 0 regressions and no error changes (total 207). The module's
  3 errors are still `PlatformModule`'s declaration errors. The baseline is regenerated for the module's step count
  (9 to 10).
- **The unmasked build (`PlatformModule.cs` deleted) succeeds.** Everything but the `IHttpModule` now compiles on
  .NET 10.
- `PlatformModule`'s `GetHttpCode() == 404` branch compiles but will not run on ASP.NET Core: routing does not throw
  for a 404. That is for the module-to-middleware slice.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes the platform module, with 1 note.
  - Chained, NuGetGallery changes `NuGetGallery.Core` (`AzureEntityList` throws it), with 1 note. It is the only
    NuGetGallery project that gets the class. `NuGetGallery.Facts` is a test project, and `NuGetGallery.Services` is
    not on the shared framework yet.
  - With each codemod alone it applies to nothing.
