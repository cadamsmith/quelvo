# 0180: [SessionState] and [ValidateInput(false)] go, views read configuration through IConfiguration, LDAP protocols get their package

Date: 2026-12-10

## Context

After ADR 0179, four groups of errors were left in `ucd-purchasing`'s web project that needed no decision:

- 12 for `[SessionState(SessionStateBehavior.Disabled)]` ("Disabled so requests can run in parallel") on three
  controllers.
- 3 for `System.DirectoryServices.Protocols` (`SearchResponse`).
- 2 for `[ValidateInput(false)]`.
- 2 for `@using System.Web.Configuration` in views. The views use it: they read
  `WebConfigurationManager.AppSettings[...]`. Six more views read `ConfigurationManager.AppSettings["PersonLookupUrl"]`
  and compile, because EF 6.5 brings `System.Configuration.ConfigurationManager`. They then read null: ASP.NET Core
  has no web.config.

The three controllers name neither `Session` nor `TempData`. Their base controller's `ErrorMessage` property uses
`TempData`, but none of the three calls it.

## Decision

- **A new codemod, `session-state-attribute`,** drops `[SessionState(SessionStateBehavior.X)]` from a class when it is
  alone in its attribute list. A trailing `//` comment on the same line goes with it.
  - ASP.NET Core's session never locks, so every request runs in parallel, which is what `Disabled` and `ReadOnly` asked
    for.
  - `Disabled` also gave the controller no session, and `ReadOnly` didn't save writes, so those two are left when the
    class names `Session` or `TempData` (MVC 5 kept TempData in session).
  - `Required` and `Default` were the lock every controller had. Taking it away comes with the framework, so they are
    dropped as well.
  - `gone-namespace-usings` lists `System.Web.SessionState`.
- **`allow-html-drop` also drops `[ValidateInput(false)]`** (simple or qualified) for the reason it drops
  `[AllowHtml]` (ADR 0159): ASP.NET Core validates no request input. `[ValidateInput(true)]` asked for validation
  ASP.NET Core doesn't have, and is left to fail to compile.
- **A new view codemod, `view-configuration`,** runs after `view-request-members`.
  - `(Web)ConfigurationManager.AppSettings[key]` and `.AppSettings.Get(key)`, simple or qualified, become
    `Configuration[key]`.
  - The view gets `@inject Microsoft.Extensions.Configuration.IConfiguration Configuration` after its leading
    directives, after a byte-order mark if there is one.
  - It loses `@using System.Configuration` and `@using System.Web.Configuration` when nothing in it names
    `ConfigurationManager` any more.
  - A view that already names something `Configuration` is left. A quoted string such as `w['Configuration']` in a
    script doesn't count.
  - `webconfig-to-appsettings` keeps the same keys, so the values are found.
- **`namespace-packages` lists `System.DirectoryServices.Protocols`** (10.0.16), and leaves it out of
  `System.DirectoryServices`' matches. That package doesn't need the other.

## Consequences

- **Eval against the ADR 0179 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 40 to 20 distinct errors. The `[SessionState]`, `ValidateInput`, view-configuration and
    LDAP errors are gone. All eight views that read settings now read them from `IConfiguration`, including the six that
    compiled and would have printed nothing.
  - `synthetic-webforms` goes from 143 to 142: an unused `System.Web.SessionState` using.
  - `ucd-crp` and `smartstore-net` take one more step each, for `[ValidateInput(false)]` on their controllers. Their
    builds stop earlier, so their errors don't move.
- What remains in `Purchasing.Mvc`:
  - `[OutputCache]`, a mapping to decide;
  - `[ChildActionOnly]`;
  - a `HandleErrorAttribute` subclass;
  - the hand-written `IpFilter`;
  - `HttpPostedFileBase`;
  - `ListItem`;
  - one RZ1031;
  - `RoleProvider`, which waits on #238.
