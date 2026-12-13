# 0101: `FormsAuthentication.SetAuthCookie` becomes a cookie sign-in, in libraries

Date: 2026-12-07

## Context

After ADR 0100, `synthetic-platform-module` had one eval error: `using System.Web.Security;`. Behind it were two more,
both in the middleware's `OnAuthenticateRequest`:
- `FormsAuthentication.SetAuthCookie(userName, false)`
- `context.Response.SuppressFormsAuthenticationRedirect = true`

The owner chose a codemod that signs in on the cookie scheme, with a note telling each app to configure that scheme.

## Decision

- **A new project codemod, `forms-signin-to-cookie-signin`,** runs after `httpexception-shim`, on libraries with
  `Microsoft.NET.Sdk` and `Microsoft.AspNetCore.App`. It does two rewrites.
- **The sign-in.** `FormsAuthentication.SetAuthCookie(name, persistent)` as a statement becomes:

  ```csharp
  await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
      new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, name) },
          CookieAuthenticationDefaults.AuthenticationScheme)),
      new AuthenticationProperties { IsPersistent = persistent })
  ```

  - **The name claim:** `User.Identity.Name` stays the name. The module's `PostAuthenticateRequest` looks roles up by
    it.
  - **The authentication type:** this is the scheme. Without one, `IsAuthenticated` is false, so every signed-in user
    would look anonymous and the module would redirect them to sign-on in a loop.
  - **The statement was compiled against the net10 ref pack before it was written into the codemod.**
- **Where `context` comes from:** the enclosing method's `HttpContext` parameter, or else `CurrentHttpContext.Value`
  (ADR 0096) where the project has it.
- **Making the caller async.** There is no blocking on the task. The enclosing method has to be one of two kinds:
  - Already `async`.
  - A private `void` method whose every use is a call statement in an `async` method of the class, such as the
    middleware's `InvokeAsync` (ADR 0100). It becomes `async Task`, and those calls get `await`.
- **Left with a note:**
  - The `cookiePath` overload.
  - A call in a lambda or local function.
  - A call with no ASP.NET Core context in reach.
  - A method that is not private, returns a value, or is called any other way.
- **The suppress.** `x.Response.SuppressFormsAuthenticationRedirect = true;` is deleted, the whole line. System.Web's
  FormsAuthenticationModule turned any 401 into a login redirect. ASP.NET Core's cookie handler only redirects on a
  challenge, and the module writes its 401 and ends the request without one. Any other assignment is left.
- **The note.** One note per project says that each app adds
  `AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(...)` and `UseAuthentication()`.
  - The cookie options are the cookie name, timeout and sliding expiration of the app's `<forms>` element. The library
    cannot see the apps' Web.config, so the note does not guess them.
  - Forms cookies cannot be read by the new app, so users sign in again.
- **`System.Web.Security` joins `gone-namespace-usings`** (ADR 0081). Its names are `FormsAuthentication`, `Membership`,
  `MachineKey` and the rest. `Roles` is not listed: as a member name (`info.Roles`) it would keep the using alive. A
  remaining `Roles.IsUserInRole` reports at its call instead.
- **The receiver checks of ADR 0097** moved to a shared `AspNetCoreReceivers` class.

## Consequences

- `quelvo eval --baseline` against the ADR 0100 baseline: 0 regressions and 1 better. The total goes from 205 to 204.
  - **`synthetic-platform-module` builds**, as its manifest expects. It is the second entry that builds, after
    `synthetic-fenwick-visitors`.
  - The build has warnings: SYSLIB0014 on `ServiceCaller`'s `WebClient`, and MSB3243/MSB3245 from leftover
    `<Reference>` items for `System.Web`, `System.Web.Extensions` and `System.Configuration`.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic: `forms-signin-to-cookie-signin` changes the platform module, with 1 note.
    `gone-namespace-usings` applies to 5 more projects (8 in all) and changes 1 more: the platform module, whose
    `System.Web.Security` using is now dead.
  - NuGetGallery: `gone-namespace-usings` applies to 2 more projects but changes none, because they still use
    `FormsAuthentication` or `Membership`. The sign-in codemod changes nothing.
- The module builds, but nothing runs it yet. Assets and permits still restore the net48 2.3.0 package. The owner chose
  to treat the port as a new package version; how the eval packs and feeds it is the next decision.
