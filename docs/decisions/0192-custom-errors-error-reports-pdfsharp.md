# 0192: customErrors and HandleErrorAttribute are kept; replay compares errors, not stacks; PDFsharp gets a patched System.Drawing.Common

Date: 2026-12-11

## Context

After ADR 0191, the fat-controller replay (legacy against Quelvo-migrated, with stubs) matched 9 of 10 requests. All
4 differences left were on the request the session sends to fail on purpose, `GET /WorkOrders/Get` with no `id`:

- **The error page.** Legacy answered with its error page and the platform's `X-Tidewater-Platform` header; migrated
  with an empty 500. Quelvo dropped `HandleErrorAttribute` with a note, and ASP.NET Core doesn't read `<customErrors>`.
  Every app in the corpus has `RemoteOnly` in Web.config and `On` in its release or production transform. In production,
  MVC 5's global `HandleErrorAttribute` rendered `Views/Shared/Error` with a 500 and marked the exception handled, so
  ELMAH and the platform's error report never saw it. The replay had turned custom errors off on the legacy side, so it
  compared the detailed page instead.
- **The error report's text.** Both sides reported the same error, but the stack trace names each platform's methods,
  and the message names the action's return type (`System.Web.Mvc.JsonResult` against `Microsoft.AspNetCore.Mvc.JsonResult`).

Separately, the migrated app ships `System.Drawing.Common` 4.7.0, which has a critical advisory (GHSA-rxg9-xrhp-64gj).
It comes in through PDFsharp 1.x, a .NET Framework-only package (ADR 0185).

## Decision

- **Custom errors are kept** (owner: "Match customErrors"):
  - `webconfig-to-appsettings` moves `<customErrors mode>` and `defaultRedirect` to `CustomErrors:Mode` and
    `CustomErrors:DefaultRedirect`, with each transform's `SetAttributes` as that environment's override.
  - `global-asax-program` turns a global, plain `HandleErrorAttribute` into a generated `MvcHandleError` exception
    filter. When custom errors apply to the request (`On`, or `RemoteOnly` from another machine), it renders
    `Views/Shared/Error` with a 500 and marks the exception handled, as MVC 5 did.
  - When they don't apply (`Off`, or `RemoteOnly` from the server itself), the request gets ASP.NET Core's developer
    exception page, which shows the exception as the detailed page did. It runs first in the pipeline.
  - A `HandleErrorAttribute` with a `View`, `Master` or `ExceptionType` is still dropped, with a note.
  - `defaultRedirect` and `<error statusCode>` pages are moved but not yet acted on.
- **Replay compares the error, not the stack** (owner: "Compare the error, not the stack"). When the two sides made the
  same call to the same stub and both texts carry a stack trace, the texts are compared without:
  - stack frames;
  - the way each platform words an argument's name;
  - the MVC namespaces (`System.Web.Mvc.`, `System.Web.Http.`, `Microsoft.AspNetCore.Mvc.`).

  If they're equal, it's the same error, which is harmless. A different exception type or message stays meaningful.
- **PDFsharp keeps its version, and `System.Drawing.Common` 10.0.16 is pinned beside it** (owner: "Pin the patched
  library, keep PDFsharp"). `package-map` mappings can now keep a package's version and only add pins. That applies to
  each PDFsharp id, MigraDoc included. System.Drawing.Common 6 and later runs only on Windows, where PDFsharp 1.x did
  anyway.
- **The quelvo-corpus fat-controller replay compares both sides with their published settings.** Legacy keeps its
  Release `customErrors` (`On`), and the migrated side takes `CustomErrors:Mode` from its `appsettings.Release.json`.

## Consequences

- **Eval against the ADR 0191 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new, and no other change.** These
  are changes to what the apps do, not whether they build. The baseline is unchanged.
- **Run on macOS against `quelvo stubs`, with the migrated fat-controller app, signed on, `GET /WorkOrders/Get` with no id:**
  - **`CustomErrors:Mode` `RemoteOnly`, from the server itself:** the developer page with MVC 5's `ArgumentException`,
    plus the platform's error report and ELMAH's mail, as legacy with custom errors off.
  - **`On`:** MVC rendered the Error view and the `ArgumentException` was never unhandled. The page itself then failed
    on macOS only, because its layout reads the database, which LocalDB can't provide there.
- The migrated app now references `System.Drawing.Common` 10.0.16 beside PDFsharp 1.50.5147.
- The Windows replay (quelvo-corpus) measures the error page against legacy with real databases.
