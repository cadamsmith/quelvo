# 0190: Web.config modules are registered as middleware, and a library's middleware sets up its own holders

Date: 2026-12-11

## Context

The next replay after the static-context app (ADR 0127) is the fat-controller app: legacy against a copy Quelvo
migrated, with Quelvo's side-effect stubs standing in for the platform's sign-on, roles, layout and error services
and for the SMTP server (ADR 0053, 0054). Its migrated copy builds, but it could not sign anyone on:

- **The module was converted but never registered.** The app's Tidewater.Platform package registers `PlatformModule` in
  `Web.config`, and `ihttpmodule-to-middleware` converts it in the ported package, keeping its name (ADR 0100). That
  ADR left registration to each app, with a note. The migrated `Program.cs` had no `UseMiddleware`, so a signed-out
  request went to the cookie login's `/login.aspx`, not the sign-on server.
- **The package's holders were never set up.** The ported package has its own `CurrentConfiguration` (ADR 0165) and
  `CurrentHttpContext` (ADR 0096), and each throws until `Configure` is called. `configuration-holder-setup` (ADR 0188)
  finds holders in referenced projects, but a package is migrated in a run of its own (the eval does it before packing,
  ADR 0102), so the app's run never sees its source.

## Decision

- **`global-asax-program` registers Web.config's modules.** Each `<add type="Ns.T, Asm">` under `system.webServer/modules`
  or `system.web/httpModules` becomes `app.UseMiddleware<Ns.T>()` after `UseAuthentication` and before
  `UseAuthorization`, where IIS ran an authentication-stage module for a page. That is what ADR 0100's note told each
  app to do by hand. The program also gets `AddHttpContextAccessor()`. Left out:
  - modules of the framework, ASP.NET and ELMAH (`System.*`, `Microsoft.*`, `Elmah.*`; ElmahCoreEx is set up on its
    own, ADR 0186);
  - the app's own modules, which are not converted, with a note;
  - a module in a referenced project that is not middleware, with a note.

  A module from a package is assumed converted, since the converter keeps its name. One that is still an
  `IHttpModule` fails when the app starts, which is loud.
- **New `middleware-holder-setup`, in a library:** a middleware (first constructor parameter `RequestDelegate`, an
  `Invoke` or `InvokeAsync`) whose project has those holders takes `IConfiguration` and `IHttpContextAccessor` in its
  constructor and calls their `Configure`. ASP.NET Core builds the middleware once when the app starts, filling those
  parameters from the app's services, so the package sets up its own holders before the first request, from inside
  the package. It runs after both holders are written, only in projects without a `Program.cs`, and leaves a middleware
  with more than one such constructor.

## Consequences

- **Eval against the ADR 0189 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** No build errors were added or
  removed; the fat-controller app and the Fenwick apps, which register the platform module too, still build with
  `UseMiddleware<Tidewater.Platform.PlatformModule>()`. The baseline is regenerated.
  - `synthetic-platform-module` and `blogengine-net` take one more step: `middleware-holder-setup` in a library with a
    converted module and holders.
- **Run, on macOS, with `quelvo stubs`:** the migrated fat-controller app (the eval's output) answers a signed-out
  `GET /` with a redirect to the sign-on stub, not `/login.aspx`. With the recorded session's ticket it validates the
  ticket, sets the `.TWAUTH` cookie, and gets the roles and the shared header from the stubs. The page then fails only
  because LocalDB does not run on macOS.
- quelvo-corpus gets a `replay-stubs-migrated` job: it ports Tidewater.Platform, migrates the app with
  `--package Tidewater.Platform=3.0.0`, and replays the `replay-stubs` recording legacy against migrated with the
  stubs. It reports differences without failing, as ADR 0127 did, and fails only when replay can't run or the migrated
  copy doesn't sign on.
- **Expected gaps, left for the replay to measure, not fixed here:** `SmtpClient` on .NET 10 doesn't read
  `<system.net><mailSettings>`, and ADR 0186 left ELMAH's error mail as a note. The digest and error mails should show
  as missing side effects.
