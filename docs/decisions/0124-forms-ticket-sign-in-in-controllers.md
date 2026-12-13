# 0124: Forms ticket sign-in, sign-out and UserData in controllers

Date: 2026-12-07

## Context

This is static-context slice 7b, after ADR 0123 registered the cookie scheme. static-context's `AccountController`
signs in by hand: it builds a `FormsAuthenticationTicket` with the user's role as `UserData`, encrypts it into an
`HttpCookie` that gets the ticket's expiry only when "remember me" is ticked, and adds it to `Response.Cookies`.
`Logout` calls `FormsAuthentication.SignOut()`. `CurrentUser.Role` reads `(User.Identity as FormsIdentity).Ticket.UserData`.
None of this compiles on ASP.NET Core. `forms-signin-to-cookie-signin` (ADR 0101) only handled `SetAuthCookie` in
class libraries.

The owner chose to carry the ticket's `UserData` in a dedicated claim (2026-12-07).

## Decision

- **`forms-signin-to-cookie-signin` also runs on web projects.** `SetAuthCookie` and
  `SuppressFormsAuthenticationRedirect` stay library-only, as before.
- **The ticket sign-in** becomes one statement, in an action of a `...Controller` class that nothing in the project
  calls:
  `await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.UserData, userData ?? string.Empty) }, scheme)), new AuthenticationProperties { IsPersistent = p });`
  It is done only for this exact shape:
  - a 6- or 7-argument ticket issued `DateTime.Now`, expiring `DateTime.Now.AddMinutes(FormsAuthentication.Timeout.TotalMinutes)`,
    on `FormsAuthentication.FormsCookiePath`;
  - an `HttpCookie(FormsAuthentication.FormsCookieName, FormsAuthentication.Encrypt(ticket))` with only `HttpOnly = true`
    and the forms path;
  - optionally `cookie.Expires = ticket.Expiration`, alone or under `if (<the ticket's persistence>)`;
  - `Response.Cookies.Add(cookie)`, with neither variable used afterwards.

  `p` is what decided the cookie's expiry: the condition, `true` when unconditional, `false` when absent, since a
  cookie without `Expires` lasted the browser session whatever the ticket said. The cookie handler gives a persistent
  cookie `ExpireTimeSpan`, which ADR 0123 set from the forms timeout.
- **`FormsAuthentication.SignOut()`** in such an action becomes
  `await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);`.
- The action becomes `async Task<T>` (or `async Task`). MVC finds actions by name, so the return type can change when
  no code in the project calls it.
- **`FormsIdentity`** typing a local (`as`, a cast, or a declaration) becomes `ClaimsIdentity`, and its
  `.Ticket.UserData` becomes `.FindFirst(ClaimTypes.UserData)?.Value`. A file that uses `FormsIdentity` any other way
  (`new FormsIdentity`, other ticket members) is left whole.
- **Left with a note:** any other ticket shape, including named arguments (NuGetGallery's issues a UTC ticket for 200
  years), a cookie used after it is added, and a sign-in outside a controller action that can become async.

## Consequences

- `quelvo eval --baseline` against the ADR 0123 baseline: 0 regressions, 1 better. static-context goes from 16 to 14
  errors: the `System.Web.Security` using (CS0234) in AccountController and CurrentUser, which `gone-namespace-usings`
  can now drop. The total goes from 170 to 168. The baseline is
  regenerated.
- The unmasked static-context build goes from 11 errors to 2: the `#if DEBUG` read in SiteSettings and the
  `MapPath` in RequestInfo, both left for later. All 14 errors left in the eval are the role filters (11 CS0616
  where they are used, 3 CS0246 in `RoleFilters.cs`), the next slice.
- Wide tier:
  - synthetic, alone: `forms-signin-to-cookie-signin` goes from 1 applicable, 1 changed, 1 note to 3, 2, 3. The new
    ones are static-context, changed with one note, and webforms, with one note for `Account/Login.aspx.cs`. Its ticket
    expires `DateTime.Now.Add(FormsAuthentication.Timeout)`. Its migrated files are byte-identical to before.
  - synthetic, pipeline: `gone-namespace-usings` changes 3 files instead of 1. The 2 new ones are static-context's
    AccountController and CurrentUser, which lose `using System.Web.Security;`.
  - NuGetGallery: 0 to 1 applicable, 0 changed, 1 note (`FormsAuthenticationService.cs`, named arguments). Its
    migrated files are byte-identical to before.
  - eShopModernizing: unchanged.
- Checked at run time on .NET 10, with the generated statements and ADR 0123's cookie configuration:
  - without "remember me": `.PINECREST=...; path=/; samesite=lax; httponly`. The legacy app's sign-in in the corpus
    recording (run 47767343673) sent `.PINECREST=...; path=/; HttpOnly`. Only `samesite=lax` is new.
  - with "remember me": the cookie gains `expires` 480 minutes out.
  - the role reads back from the claim; a null role reads back as an empty string.
  - sign-out expires the cookie, and the next `[Authorize]` request redirects (302).

  The recording has no remember-me sign-in or sign-out to compare those with.
- Existing sessions do not survive: forms cookies cannot be read (ADR 0123's note says so).
