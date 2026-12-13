# 0191: What the fat-controller replay found: required parameters, mail, ELMAH's error mail, private caching, compression

Date: 2026-12-11

## Context

The fat-controller app's first replay, legacy against Quelvo-migrated with side-effect stubs (ADR 0190, quelvo-corpus
`replay-stubs-migrated`), signed on and matched 5 of 10 requests. The rest showed 13 meaningful differences, which
came down to five causes. The owner decided each one.

1. **A missing required parameter.** `GET /WorkOrders/Get` with no `id`: MVC 5 refused to call an action whose
   parameter of a non-nullable simple type had no value. It threw `ArgumentException` ("The parameters dictionary
   contains a null entry for parameter 'id'…"), so the request failed with 500, and the platform and ELMAH reported it.
   ASP.NET Core passes 0 and runs the action, which answered 200 "Work order not found", and nobody was told.
2. **Mail.** `SmtpClient` on .NET Framework read `<system.net><mailSettings>` from Web.config; .NET 10's reads no
   config file, so `new SmtpClient()` has no server. The overdue digest failed ("0 sent, 1 failed").
3. **ELMAH's error mail.** ADR 0186 left `<errorMail>` as a note, so error alerts stopped.
4. **`Cache-Control: private`** (ADR 0132) was sent on two responses where System.Web sent none: the platform module's
   sign-on redirect, and the 404 for a URL no route matched.
5. **`Vary: Accept-Encoding`**, which IIS adds when it compresses a response.

## Decision

- **Required parameters fail as in MVC 5** (owner: "Fail like MVC 5 did"). `global-asax-program` adds
  `MvcRequiredParameters`, an MVC action filter, to an app with views. Before an action runs, for each parameter of a
  non-nullable value type that converts from a string (an `int id`, a `DateTime`), has no default and isn't bound from
  the body or services, it throws MVC 5's `ArgumentException` when the request gave no usable value. Controllers with
  `[ApiController]` are left: Web API 2 answered such a request differently.
- **Mail keeps `SmtpClient`, with Web.config's settings** (owner: "Same SmtpClient, settings from appsettings"):
  - `webconfig-to-appsettings` moves `<mailSettings>` to `Smtp:DeliveryMethod`, `From`, `PickupDirectoryLocation`,
    `Host`, `Port`, `EnableSsl`, `DefaultCredentials` and `UserName`. A transform's `SetAttributes` on `<smtp>` or
    `<network>` becomes that environment's override, and any other mail transform gets a note. A password is never
    moved into a settings file; a note says to set `Smtp:Password` from user-secrets or an environment variable.
  - New `smtp-client-settings`: each `new SmtpClient()` with no arguments and no initializer becomes
    `MailSettings.NewClient()`, a class written into the project that applies those settings through its
    `CurrentConfiguration` holder. It writes the holder when the project has none, and `configuration-holder-setup`
    sets it up. A `MailMessage` built without a From, which `<smtp from>` used to fill, gets a note.
  - Microsoft calls `SmtpClient` "not recommended" for new code. Keeping it was the owner's choice, for the same mail as
    before. Moving to MailKit would be a rewrite.
- **ELMAH's error mail through ElmahCoreEx** (owner: "Yes, with ElmahCoreEx's mail notifier"). `webconfig-to-appsettings`
  moves `<errorMail>`'s attributes to `Elmah:ErrorMail:*`, and `global-asax-program` adds an `ErrorMailNotifier`. It
  falls back to the `Smtp` settings for the sender, server, port, SSL and credentials, as ELMAH fell back to
  `<mailSettings>`. The mail's layout is ElmahCoreEx's.
- **`Cache-Control: private` only where System.Web sent it** (a fidelity fix, no owner call needed). It goes only on a
  request a route matched. In an app with Web.config modules, it is registered after them, so a response a module ends
  gets none. A challenge from `UseAuthorization` or `[Authorize]` still gets it.
- **Replay treats `Vary: Accept-Encoding` as noise** (owner: "Replay treats it as noise"). Compression is the host's
  choice: IIS, a proxy or a CDN. A `Vary` difference in any other header is still meaningful.
- **`System.Security.Cryptography.Pkcs` 10.0.16 is pinned with ElmahCoreEx**, as with EF6. ElmahCoreEx 3.0.0 pulls
  `Microsoft.Data.SqlClient` 7.1.0 and with it Pkcs 9.0.18, which now has high-severity advisories (NU1903).

## Consequences

- **Eval against the ADR 0190 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** No build errors were added or
  removed. Every app that built still builds, and the test results are unchanged. The baseline is regenerated.
  `synthetic-fat-controller` and `bonobo-git-server` take one more step: `smtp-client-settings`.
- **Run on macOS against `quelvo stubs`, with the migrated fat-controller app** (the eval's output), mail pointed at the
  SMTP stub:
  - A signed-out `GET /` redirects to the sign-on stub with no `Cache-Control`, as legacy did.
  - Signed on, `GET /WorkOrders/Get` with no `id` answers 500, with MVC 5's "The parameters dictionary contains a null
    entry for parameter 'id'…". The platform gets its error report (`POST /errorlog/errors`), and ELMAH's error mail
    reaches the SMTP stub, addressed to `fleet-systems@marlowe.example` with the subject "Marlowe Fleet error".
  - The digest mail needs the database, which LocalDB can't provide on macOS. The Windows replay measures it.
- The quelvo-corpus replay sets `Smtp__Host`, `Smtp__Port` and `Elmah__ErrorMail__Async` for the migrated side, as its
  legacy Web.config is pointed at the stub and ELMAH set to send in the request.
- **Not in this change:** the migrated fat-controller app also has `System.Drawing.Common` 4.7.0, which has a critical
  advisory (GHSA-rxg9-xrhp-64gj). It comes from PDFsharp, a .NET Framework-only package (ADR 0185).
