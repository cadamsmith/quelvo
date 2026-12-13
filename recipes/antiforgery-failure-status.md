# Anti-forgery failures change from 500 to 400

## Detect

- `[ValidateAntiForgeryToken]` on MVC 5 actions; `@Html.AntiForgeryToken()` in views.
- `AntiForgeryConfig` settings in `Global.asax` or `App_Start`.

## Steps

1. Decide with the owner whether a failed token stays a 500 (legacy) or becomes a 400 (ASP.NET Core's default).
2. To keep 500: replace the attribute with an authorization filter that calls
   `IAntiforgery.ValidateRequestAsync(HttpContext)` and lets `AntiforgeryValidationException` reach the exception
   handler (order 1000, as Core's own attribute).
3. Send `X-Frame-Options: SAMEORIGIN` with every page that renders a token, as MVC 5 did: wrap the registered
   `IAntiforgery` and set the header in `GetAndStoreTokens` when the response has none. Skip this if the app sets
   `AntiForgeryConfig.SuppressXFrameOptionsHeader = true` or sends its own framing policy. `global-asax-program` does
   this when views call `@Html.AntiForgeryToken()`: it writes `MvcAntiforgery` into Program.cs
   ([ADR 0130](../docs/decisions/0130-antiforgery-x-frame-options.md)). A framing policy that IIS sent from
   `<customHeaders>` is still a hand step.
4. Keep the form field name (`__RequestVerificationToken`, unchanged); set the cookie name to
   `__RequestVerificationToken` if anything outside the app reads it.

## Gotchas

- MVC 5 threw `HttpAntiForgeryException`, so the client saw the error page with a 500. ASP.NET Core's
  `[ValidateAntiForgeryToken]` returns a 400 with an empty body.
- ASP.NET Core's `Html.BeginForm` adds a token on its own for POST forms; with an explicit
  `@Html.AntiForgeryToken()` it still renders only one.
- MVC 5's `@Html.AntiForgeryToken()` sent `X-Frame-Options: SAMEORIGIN` with every page that rendered a token.
  ASP.NET Core sends it only when it issues a new antiforgery cookie, so the first form page a visitor opens has it
  and later ones (Edit, Delete) do not, and can be framed by another site. No error and no warning; a test that
  opens one page with a fresh client never sees it (quelvo-corpus MIGRATION-LOG entry 26).
- Cookie attributes change (`SameSite=Strict`, a data-protection value), so tokens from the old app are never valid.
- Razor Pages validates every POST on its own. To keep a 500, add `IgnoreAntiforgeryTokenAttribute` as a page
  convention and the throwing filter as another; the filter must skip GET, HEAD, OPTIONS and TRACE, because
  `ValidateRequestAsync` does not.
- A Web Forms rewrite gains a token on purpose: ViewState and event validation did that job in legacy, and a tampered
  post was a 500 ([ADR 0015](../docs/decisions/0015-webforms-rewrite-keeps-behaviour-not-mechanics.md)). The rule
  below still holds for MVC.
- Actions that lacked validation in legacy must not gain it silently
  ([migration-knowledge](../docs/migration-knowledge.md)).

## Verify

- Replay a POST without the token and with a stale token; compare status codes.
- Replay a normal form round trip: GET the form, POST with its token.
- Replay two form pages in one session: both carry `X-Frame-Options: SAMEORIGIN` on both sides.
