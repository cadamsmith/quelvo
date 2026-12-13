# OWIN authentication to ASP.NET Core authentication

## Detect

- `GetOwinContext().Authentication` (`SignIn`, `SignOut`, `Challenge`, `User`, `AuthenticationResponseGrant`), or an
  injected `IAuthenticationManager`.
- An OWIN `Startup` whose `Configuration(IAppBuilder)` (or a method it calls) registers `UseCookieAuthentication`,
  `UseWsFederationAuthentication`, `UseOpenIdConnectAuthentication`, `UseExternalSignInCookie` or
  `SetDefaultSignInAsAuthenticationType`.
- A project class deriving from OWIN's `AuthenticationHandler<T>` or `AuthenticationMiddleware<T>`
  (`Microsoft.Owin.Security.Infrastructure`): the app's own authentication middleware.

## Steps

1. The calls. `owin-authentication-calls` rewrites `X.GetOwinContext().Authentication.M(...)` to the `HttpContext`
   extension methods, awaited, where `X` is a context or request it knows
   ([ADR 0228](../docs/decisions/0228-owin-authentication-calls.md)):
   - `SignIn(props, identity)` becomes `SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), props)`,
     and so does a grant.
   - `SignOut(a, b)` and `Challenge(props, a)` become one call per scheme.
   - `.Authentication.User` becomes the context's `User`.

   It makes the method around the call `async`, and changes the interface and abstract members of the same name and
   their callers with it. Calls it leaves have a note. Do those by hand, in the same way, without blocking on the task.
   The usual ones are:
   - a call in a method that returns a value;
   - an `IOwinContext` passed around, or an injected `IAuthenticationManager`;
   - `GetExternalLoginInfoAsync`.
2. The registration. Each `app.UseXAuthentication(options)` becomes a scheme in `Program.cs`, before `builder.Build()`:
   `builder.Services.AddAuthentication(defaultScheme).AddCookie(...)`, `.AddWsFederation(...)`
   (package `Microsoft.AspNetCore.Authentication.WsFederation`), `.AddOpenIdConnect(...)`. Then add
   `app.UseAuthentication(); app.UseAuthorization();` after `UseRouting()`.
   - Cookie options carry over by name (`LoginPath`, `ExpireTimeSpan`, `SlidingExpiration`, `CookieName` →
     `Cookie.Name`).
   - `Provider.OnApplyRedirect` becomes `Events.OnRedirectToLogin`.
   - `SetDefaultSignInAsAuthenticationType(x)` becomes `options.DefaultSignInScheme = x`.
3. A provider chosen at run time. Some apps pick the authentication setup from configuration and resolve it from their
   container in `Startup` (`container.Resolve<IAuthenticationProvider>().Configure(app)`). ASP.NET Core needs the
   schemes registered before the container is built.
   - Read the same setting from `builder.Configuration` in `Program.cs` and register the matching schemes there.
   - Keep the provider classes for their sign-in and sign-out code.
   - Remove their `Configure(IAppBuilder)` member, and the interface member that declares it.
4. The app's own authentication middleware. Port it only when it does more than a stock handler.
   - Plain NTLM or Kerberos (an SSPI handshake over `WWW-Authenticate`) becomes `AddNegotiate()` (package
     `Microsoft.AspNetCore.Authentication.Negotiate`). Put what it added after sign-in in an `IClaimsTransformation`
     or the handler's `Events.OnAuthenticated`: extra claims, a directory lookup, a redirect to a page that creates
     unknown users.
   - Otherwise, port it to ASP.NET Core's `AuthenticationHandler<TOptions>`:
     - `AuthenticateCoreAsync` becomes `HandleAuthenticateAsync`, returning `AuthenticateResult`.
     - `ApplyResponseChallengeAsync` becomes `HandleChallengeAsync`.
     - A callback path that `InvokeAsync` handled becomes `IAuthenticationRequestHandler.HandleRequestAsync`, or a
       `RemoteAuthenticationHandler<T>`.
   - Register it with `AddScheme<TOptions, THandler>(name, ...)`.
5. Remove the OWIN `Startup` and its `[assembly: OwinStartup]` once nothing in it is left. Then remove the
   `Microsoft.Owin*` and `Owin` packages.

## Gotchas

- The OWIN packages are .NET Framework packages, but they restore on .NET 10 and their code compiles. A `Startup`, a
  `Configure(IAppBuilder)` or the app's own OWIN middleware builds without an error and never runs.
  `global-asax-program` notes an OWIN `Startup` ([ADR 0226](../docs/decisions/0226-owin-startup-and-constructed-classes.md)).
  Until step 2 is done, nobody can sign in: replay shows 401s or redirects where the legacy app had a signed-in user.
- Scheme names differ for some middleware. Code that names a scheme by string must agree with the registration.
  - The cookie scheme is `"Cookies"` in both: OWIN's `CookieAuthenticationDefaults.AuthenticationType` and ASP.NET
    Core's `.AuthenticationScheme`.
  - WS-Federation is OWIN's `"Federation"` (`WsFederationAuthenticationDefaults.AuthenticationType`) but ASP.NET Core's
    `"WsFederation"` (`WsFederationDefaults.AuthenticationScheme`). Either register the scheme under OWIN's name, or
    change both sides.
- OWIN picked the middleware for a sign-in by the identity's `AuthenticationType`, and the codemod passes that as the
  scheme. An identity built without one goes to the default sign-in scheme. Its user is also not authenticated
  (`IsAuthenticated` is false), so give it the scheme's name.
- OWIN's `Challenge` only marked the response, and the middleware acted on the 401 at the end of the request. ASP.NET
  Core's `ChallengeAsync` writes the 401 or redirect at once. Code that sets the status or writes the body after the
  challenge can now overwrite it.
- A custom header that stops the login redirect (an `AuthNoRedirect` checked in `OnApplyRedirect`) moves to
  `Events.OnRedirectToLogin`: leave `context.Response.StatusCode = 401` instead of redirecting.
- Existing sign-in cookies are protected by OWIN's machine key, so the new app cannot read them: users sign in again
  at cutover.

## Verify

- `dotnet build` is clean, with no `GetOwinContext` left and no `Microsoft.Owin` package referenced.
- Replay a recording that signs in, uses a page that needs the signed-in user, and signs out. Do it once per scheme the
  app can be configured with.
- For the app's own middleware, replay its challenge and its callback. The handshake headers and the redirect
  targets should match the legacy app.
