# Forms authentication to cookie authentication

## Detect

- `<authentication mode="Forms">` and `<forms loginUrl=...>` in `web.config`.
- `FormsAuthentication.SetAuthCookie`, `FormsAuthentication.SignOut`, `FormsAuthenticationTicket`.
- `<authorization>` rules in `web.config`; `<machineKey>` settings.

## Steps

1. Add cookie authentication (`AddAuthentication().AddCookie()`), with the same login path, timeout and sliding expiration.
   `global-asax-program` writes it into `Program.cs` from `<forms>`, with `UseAuthentication()` after `UseRouting()`
   ([ADR 0123](../docs/decisions/0123-forms-to-cookie-authentication-config.md)). It writes out forms' defaults
   (`.ASPXAUTH`, 30 minutes, `/login.aspx`), which ASP.NET Core does not share. `requireSSL` set by a `Web.X.config`
   transform makes the cookie `Secure` in that environment only. Other attributes (`defaultUrl`, `domain`, `path`,
   ...) and `<credentials>` leave it to you, with a note.
2. Replace `SetAuthCookie`/`SignOut` with `HttpContext.SignInAsync`/`SignOutAsync` and a `ClaimsPrincipal`. In a class
   library, the `forms-signin-to-cookie-signin` codemod does `SetAuthCookie(name, persistent)` where an ASP.NET Core
   context is in reach and the method can become `async Task`
   ([ADR 0101](../docs/decisions/0101-forms-signin-to-cookie-signin-in-libraries.md)). In a web project's controllers
   it does the hand-made sign-in (a `FormsAuthenticationTicket` issued now for the forms timeout, its `HttpCookie`,
   `Response.Cookies.Add`) and `FormsAuthentication.SignOut()`, and makes the action `async Task<...>`
   ([ADR 0124](../docs/decisions/0124-forms-ticket-sign-in-in-controllers.md)). The cookie is persistent exactly when
   the old code gave it the ticket's expiry. A ticket made with named arguments, another lifetime, or a cookie used
   afterwards is left with a note.
3. Move `web.config` `<authorization>` rules to `[Authorize]` attributes or authorization policies.
4. Move roles and custom ticket `UserData` into claims. The codemod puts the ticket's `UserData` in a
   `ClaimTypes.UserData` claim and turns `(x as FormsIdentity).Ticket.UserData` into
   `x.FindFirst(ClaimTypes.UserData)?.Value` on a `ClaimsIdentity`. Code that splits it into roles still needs role claims.
5. Decide how existing logged-in users are handled at cutover (usually: everyone logs in again).

## Gotchas

- Machine-key-dependent cookies and encryption do not carry over: old auth cookies cannot be read by the new app, and anything else encrypted with the machine key needs a migration path.
- Redirect behavior differs for unauthenticated API/AJAX calls (302 to login versus 401). Checked on .NET 10: the
  cookie handler answers a request with `X-Requested-With: XMLHttpRequest` with a 401, where forms redirected. A page
  whose script follows the redirect after a session expires now sees the 401.
- The redirect to the sign-in page is an absolute URL with upper-case escapes
  (`http://host/Account/Login?ReturnUrl=%2Fcalendar%2F...`); forms sent `/Account/Login?ReturnUrl=%2fcalendar%2f...`.
  `Response.SuppressFormsAuthenticationRedirect = true` has nothing to suppress: the cookie handler only redirects on a
  challenge, not on a 401 the app writes itself.
- Give the `ClaimsIdentity` an authentication type (the scheme name). Without one, `IsAuthenticated` is false and a
  signed-in user looks anonymous; code that redirects anonymous users then loops.
- Cookie name, path, `SameSite` and `Secure` defaults differ. Checked on .NET 10: the sign-in cookie gains
  `samesite=lax`, where forms sent `path=/; HttpOnly` alone.
- Running old and new side by side (strangler-fig) needs a shared-cookie plan, or users log in twice.
- `[Authorize]`, `[Authorize(Roles = ...)]` and `[AllowAnonymous]` keep their meaning; they move to
  `Microsoft.AspNetCore.Authorization`, and `mvc-api-moves` adds that using
  ([ADR 0088](../docs/decisions/0088-authorization-attribute-usings.md)). `[Authorize(Users = ...)]` has no counterpart:
  write a policy that checks the name.
- A subclass of MVC 5's `AuthorizeAttribute` (overriding `AuthorizeCore` or `HandleUnauthorizedRequest`) has nothing
  to override on ASP.NET Core. `authorize-attribute-filter` makes it an `Attribute` and `IAuthorizationFilter`, keeping
  its methods and its uses, with an `OnAuthorization` that skips `[AllowAnonymous]` as MVC 5 did
  ([ADR 0125](../docs/decisions/0125-authorize-attribute-subclasses-as-authorization-filters.md)). `IsAjaxRequest()`
  becomes the `X-Requested-With` header only, where MVC 5 also read it from the query string, form and cookies, and its
  `JsonResult` uses the app's JSON options (PascalCase only if `Program.cs` sets `PropertyNamingPolicy = null`). One that
  overrides `OnAuthorization` keeps it as its filter method: `base.OnAuthorization` becomes a generated copy of MVC 5's
  check, `HttpUnauthorizedResult` a `ChallengeResult`, and subclasses' overrides follow
  ([ADR 0177](../docs/decisions/0177-authorize-attributes-that-override-onauthorization.md)). A DI container no longer
  sets an attribute's properties: resolve services from `filterContext.HttpContext.RequestServices`. One that sets `AuthorizeAttribute`'s `Roles` or `Users`, or has a subclass
  overriding `AuthorizeCore` or `HandleUnauthorizedRequest`, is left with a note: make it a filter by hand, or a policy
  (a requirement and handler) used as `[Authorize(Policy = "X")]`.

## Verify

- Replay needs auth/session continuity: log in against each app and map recorded sessions to fresh ones; cookie names are normalized as noise.
- Compare redirects and status codes for anonymous requests to protected URLs.
- Integration test for login, logout and a protected page.
