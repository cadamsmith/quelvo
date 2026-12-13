# 0096: `HttpContext.Current` in a library reads a static accessor the app configures

Date: 2026-12-07

## Context

This is the fourth slice of porting the net48 `Tidewater.Platform` package (ADRs 0093 to 0095). The module's 5
eval errors are all declaration-level: `PlatformModule` (an `IHttpModule`) and `SignOnClient.ServiceUrl(HttpRequest)`.
To see what lies behind them, the migrated module was built with `PlatformModule.cs` deleted and `ServiceUrl` stubbed.
That build reported 9 errors:
- `HttpContext.Current` ×5, in `PlatformUser`, `ErrorReporter` and `PlatformLayout`
- `HtmlString` ×3
- `HttpException` ×1

The package's public API is static. `PlatformUser.Current`, `PlatformUser.IsInRole(...)` and `PlatformLayout.Header()`
are called from the apps' views, controllers and helpers, and they read `HttpContext.Current` inside. The owner chose
between three designs:
- **A static accessor the library owns.** This keeps the API.
- **Injected `IHttpContextAccessor` services.** Every consumer changes.
- **Microsoft's System.Web adapters package.** This adds a runtime dependency, and its coverage of this module was not
  checked.

The owner chose the static accessor. It is the native route ADRs 0046, 0081 and 0094 took. `docs/` had no earlier
decision on System.Web adapters.

## Decision

- **A new project codemod, `httpcontext-current-accessor`,** runs after `aspnetcore-framework-reference`. It applies to
  a `Microsoft.NET.Sdk` project that references `Microsoft.AspNetCore.App` (ADR 0095).
  - Each read of `HttpContext.Current`, or `System.Web.HttpContext.Current`, becomes `CurrentHttpContext.Value`.
  - The project gets `CurrentHttpContext.cs` beside its project file, in its `RootNamespace` (or the project file's
    name). It is a public static class holding the app's `IHttpContextAccessor`.
    - `Value` is the current request, or null outside one, as before.
    - Until `Configure` is called, `Value` throws `InvalidOperationException`. Without that, a missing setup line would
      quietly make every request look anonymous.
  - Files outside the root namespace get a using for it. Files that still name `HttpContext`, `HttpRequest` or
    `HttpResponse` get `using Microsoft.AspNetCore.Http;`.
  - A note says what each consuming app adds to `Program.cs`: `builder.Services.AddHttpContextAccessor();` and, after
    `Build()`, `CurrentHttpContext.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());`. The apps
    consume the package from a feed, so the codemod cannot see them from the library. How they consume the ported
    package is still the owner's later decision.
- **Left alone:**
  - Web projects, which can inject.
  - Reads through a using alias.
  - Assignments to `HttpContext.Current`. NuGetGallery's test base class installs a fake that way.
  - A project that already has a `CurrentHttpContext`, with a note.
- **Not rewritten here:** request and response members that moved. They are the next slice.
- **Correction to ADR 0095:** it said the explicit `<Reference Include="System.Web" />` resolves on .NET 10. It does
  not: the build warns `MSB3245`. The SDK references the `HttpUtility` facade by itself. ADR 0095's context is
  corrected; its decision is unchanged.

## Consequences

- `quelvo eval --baseline` against the ADR 0095 baseline: 0 regressions and no error changes. The module still has its
  5 declaration-level errors. The baseline is regenerated for the module's step count (6 to 7).
- In the unmasked build (`PlatformModule.cs` deleted, `ServiceUrl` stubbed), the count stays at 9 but the errors
  change:
  - The 5 `HttpContext` errors are gone.
  - 5 request-member errors now show:
    - `RawUrl` in `ErrorReporter`
    - `Url` and `ApplicationPath` in `PlatformLayout`
    - `UserHostAddress` in `PlatformUser`
    - `Split` on the `StringValues` that `Headers[...]` now returns, in `PlatformUser`
  - These are the next slice. `ApplicationPath` was `"/"` at the root where `PathBase` is `""`, so a plain rename would
    drop the slash `SignOutLink` builds on.
  - Expect the module's eval count to rise once `PlatformModule`'s declaration errors clear, as ADR 0090 saw.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes the platform module, with 1 note.
  - Chained, NuGetGallery has 2 applicable and changes 1: `NuGetGallery.Core`'s `AuditActor`. `NuGetGallery.Facts`
    only assigns the context, so it is left.
  - With each codemod alone it applies to nothing.
- A test that installed a fake with `HttpContext.Current = ...` no longer reaches library code that reads the holder.
  The httpcontext-current recipe says to configure the holder instead.
