# 0123: `<forms>` becomes cookie authentication in Program.cs

Date: 2026-12-07

## Context

This is static-context slice 7a (ADR 0122). static-context signs in with forms authentication and protects its
screens with `[Authorize]` and its own role attributes. Program.cs had `UseAuthorization()` and a note saying no sign-in
was configured. Until a cookie scheme is registered, `SignInAsync` throws and so does a challenge. So the sign-in
code (the next slice, as the owner chose: the ticket's UserData in a dedicated claim) cannot be checked at run time
before this.

Six synthetic apps have `<authentication mode="Forms">`: static-context, fat-controller and the four fenwick apps.
- static-context: `<forms loginUrl="~/Account/Login" name=".PINECREST" timeout="480" slidingExpiration="true" />`.
  Its Release and Staging transforms set `requireSSL="true"`.
- The fenwick apps sign in through the platform module, whose `SetAuthCookie` became a cookie-scheme sign-in (ADR
  0101). That note already said each app must register the scheme.

## Decision

- **`global-asax-program` reads `<authentication mode="Forms">`** from Web.config, as it reads `<sessionState>`
  (ADR 0080). Into Program.cs it writes `AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(...)`
  with:
  - `LoginPath` from `loginUrl` (`~/x` → `/x`; a bare name gets a `/`);
  - `Cookie.Name` from `name`;
  - `ExpireTimeSpan` from `timeout`, in minutes;
  - `SlidingExpiration` from `slidingExpiration`;
  - `Cookie.SecurePolicy` from `requireSSL`.
- **Forms' defaults are written out** when an attribute is missing: `/login.aspx`, `.ASPXAUTH`, 30 minutes, sliding.
  ASP.NET Core's own defaults (`.AspNetCore.Cookies`, 14 days) would change behaviour silently.
- **`requireSSL` per environment.**
  - The policy is `Always` where it is true. Otherwise it is `None`, because the forms cookie was not `Secure` then,
    and ASP.NET Core's default `SameAsRequest` would mark it `Secure` over HTTPS.
  - A `Web.X.config` transform that only sets `requireSSL` with `SetAttributes` makes it per environment:
    `builder.Environment.IsProduction() || builder.Environment.IsStaging() ? Always : None`.
  - Environment names map as `webconfig-to-appsettings` maps transform files: Release → Production unless there is a
    `Web.Production.config`. That method is now shared.
- **`app.UseAuthentication()`** goes after `UseRouting()` and before `UseAuthorization()`. It is added whenever forms
  is set up, with or without `[Authorize]`.
- **Left with a note:**
  - attributes it does not map (`defaultUrl`, `domain`, `enableCrossAppRedirects`, ...), or `path`, `protection` or
    `cookieless` at values other than their defaults;
  - child elements such as `<credentials>`;
  - a `loginUrl` outside the app;
  - a transform that changes `<forms>` in any other way, or turns `requireSSL` off.

  The note names what stopped it, and the old "no sign-in is configured" note stays.
- **The note.** With forms set up, a note replaces "no sign-in is configured". It says that users sign in again, and
  that sign-in code must use the cookie scheme. It also names the two differences checked below. The "Session_Start
  reads context.User" note (ADR 0090) is dropped, because `UseAuthentication` now runs before that middleware.

## Consequences

- `quelvo eval --baseline` against the ADR 0122 baseline: 0 regressions and no error changes. The 8 entries that built
  still build, including the five forms apps with the new block. static-context stays at 16 and the total at 170.
  The regenerated baseline is identical to the old one.
- The unmasked static-context build stays at 11 errors. Its Program.cs compiles.
- Checked at run time on .NET 10, in a scratch app with the block generated for static-context and one `[Authorize]`
  action. The legacy answers come from the corpus CI recording (`quelvo-corpus` run 47767343673).
  - Anonymous `GET /calendar/2030-03-06`: 302 to
    `http://127.0.0.1:5199/Account/Login?ReturnUrl=%2Fcalendar%2F2030-03-06`. The legacy app answered 302 to
    `/Account/Login?ReturnUrl=%2fcalendar%2f2030-03-06`: relative, with lower-case escapes.
  - The same with `X-Requested-With: XMLHttpRequest`: 401, where forms authentication redirected every 401.
  - Both are named in the note and the recipe, not changed here.
- Wide tier, synthetic tree:
  - `global-asax-program` notes go from 39 to 43 alone. Each fenwick app gains the forms note.
  - In the pipeline the count stays at 32. For each fenwick app, the forms note replaces the "Session_Start reads
    context.User" note; checked on fenwick-visitors against a migration from before the change.
  - Every other count is unchanged in all three trees, and all pass.
