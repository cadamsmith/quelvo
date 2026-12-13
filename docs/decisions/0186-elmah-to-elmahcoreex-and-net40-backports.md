# 0186: ELMAH becomes ElmahCoreEx; .NET Framework 4.0's back-port packages are dropped

Date: 2026-12-10

## Context

ADR 0185's lists showed `elmah.corelibrary` 1.2.2, a .NET Framework-only package, in the four Fenwick apps and
`synthetic-fat-controller`. Those apps otherwise build cleanly, and they are the ones meant to be replayed.

- The Fenwick apps register ELMAH in Web.config: its modules, an `elmah.axd` handler, `<elmah>` with an XML file log,
  `allowRemoteAccess="false"`, `<errorMail>`, a 404 `<errorFilter>`, and `<location path="elmah.axd">` that allows one
  role.
- fat-controller also calls `ErrorSignal.FromCurrentContext().Raise(ex)` in three controllers.

The owner chose ElmahCore, the ASP.NET Core port. Checked on 2026-12-10:

- **ElmahCore 2.1.2** (netstandard2.0, no release since April 2024) pulls in `System.Data.SqlClient` 4.8.2. Restore flags
  it with a high-severity and a moderate advisory (GHSA-98g6-xh36-x2p7, GHSA-8g2p-5pqh-5jmc).
- **ElmahCoreEx 3.0.0** is a maintained fork:
  - Apache-2.0, net10.0, releases 2.1.5/2.1.6 in February 2026 and 3.0.0 in September 2026;
  - one maintainer, about 115k downloads;
  - it uses `Microsoft.Data.SqlClient` 7.1.0, and restore flags nothing.
  - Its API is ElmahCore's: same namespace, `AddElmah<T>`, `UseElmah`, and `ElmahOptions`' `Path`, `LogPath` and
    `OnPermissionCheck`.

The owner chose ElmahCoreEx.

Checked on .NET 10.0.16 in a scratch web app with ElmahCoreEx 3.0.0:

- the generated setup logs a handled error as an XML file under the content root's `App_Data/elmah`;
- `/elmah.axd` answers 200 to a local request in the allowed role;
- a denied request is challenged, so with cookie authentication it is sent to sign in.
- The static `ElmahExtensions.RaiseError(ex)` is `[Obsolete]` (CS0618). `HttpContext.RaiseError(ex)` is not, and it
  logs the same way.

Separately, `Microsoft.Net.Http`, `Microsoft.Bcl`, `Microsoft.Bcl.Build` and `Microsoft.Bcl.Async` were on the lists.
They back-ported `HttpClient` and `async`/`await` to .NET Framework 4.0, and .NET 10 has them built in.
`Microsoft.AspNet.Mvc.Futures` sat unused in Bonobo's test project.

## Decision

- **`package-map` moves `elmah.corelibrary`, `elmah` and `Elmah.Mvc` to ElmahCoreEx 3.0.0.** It drops the four back-ports
  with the other runtime polyfills. `unused-package-drop` drops `Microsoft.AspNet.Mvc.Futures` when nothing uses
  `Microsoft.Web.Mvc`.
- **`global-asax-program` sets up ElmahCoreEx** when the project references it:
  - `AddElmah` (`AddElmah<XmlFileErrorLog>` for ELMAH's XML log, the in-memory log otherwise), with
    `Path = "elmah.axd"` so the URL stays.
  - **`LogPath` is written as an absolute path under the content root**
    (`Path.Combine(builder.Environment.ContentRootPath, "App_Data", "elmah")`), not ELMAH's `~/App_Data/elmah`.
    Running a migrated Fenwick app showed that ElmahCoreEx resolves `~/` against the web root: errors were written to
    `wwwroot/App_Data/elmah`, where the static files middleware serves them (stack traces, cookies, server variables).
    System.Web never served `App_Data`. With the fix, the same request's error file is under the content root, and
    asking for it gives 404.
  - `OnPermissionCheck` is always set. ELMAH allowed local requests only unless `allowRemoteAccess` said otherwise. The
    check reads as System.Web's `IsLocal` did: the loopback address or the server's own. It is combined with the roles
    a simple `<allow roles>` + `<deny users="*">` for `elmah.axd` allowed.
  - `app.UseElmah()` goes after `UseAuthentication`/`UseAuthorization`, as ElmahCoreEx's README requires.
  - Notes for what is not translated: `<errorMail>` (an `ErrorMailNotifier`), `<errorFilter>`, other log stores, other
    authorization shapes, and remote access with no rule.
- **A new codemod, `elmah-raise-error`.** In a controller, `ErrorSignal.FromCurrentContext().Raise(ex)` and
  `.FromContext(c).Raise(ex)` → `HttpContext.RaiseError(ex)`. It is awaited in an async method and waited for otherwise,
  since ELMAH's `Raise` was synchronous and ASP.NET Core has no synchronization context to deadlock on.
  - Only in such a file does `using Elmah;` become `using ElmahCore;`.
  - Calls outside a controller are left to fail to compile.

## Consequences

- **Eval against the ADR 0185 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** No errors were added or removed.
  The baseline is regenerated.
  - The four Fenwick apps now have **no** .NET Framework-only packages; `synthetic-fat-controller` has one left
    (PDFsharp). All five still build.
  - `nuget-gallery` and `smartstore-net` drop the back-ports they referenced directly. A version of `Microsoft.Net.Http`
    still comes in through other packages.
  - `bonobo-git-server` takes one more step: the unused Mvc.Futures.
- **Run, not just built.** `synthetic-fenwick-assets`, from the eval's migrated folder, starts on .NET 10 with ElmahCoreEx.
  - `/elmah.axd` sends an anonymous request to sign in (302 with `ReturnUrl`), as ELMAH's 401 did.
  - An unhandled error is logged under the content root's `App_Data/elmah`.
  - The home page itself fails for a reason outside this change. EF6's named-connection `DbContext` reports "No
    connection string named 'AssetsEntities' could be found in the application config file": EF6 still looks for
    web.config. That is a candidate for the next slice.
- NuGet Gallery references ELMAH as `NuGet.StrongName.elmah.corelibrary`, a strong-named repack that `package-map`
  doesn't move. Its `TableErrorLog : ErrorLog` keeps compiling against it. The first run, which renamed every
  `using Elmah;`, broke that, so the rename is now limited to files where a call moved.
