# 0130: X-Frame-Options with every antiforgery token, through a generated IAntiforgery wrapper

Date: 2026-12-07

## Context

The signed-in replay of static-context against its own migration (ADR 0127) found `X-Frame-Options: SAMEORIGIN`
missing on 4 signed-in pages: the calendar twice, Members and Admin. Each renders the layout's sign-out form with
`@Html.AntiForgeryToken()`.

MVC 5's `AntiForgery.GetHtml` added the header every time it rendered a token, unless
`AntiForgeryConfig.SuppressXFrameOptionsHeader` was set. ASP.NET Core's `DefaultAntiforgery.GetAndStoreTokens` sets it
only in `SaveCookieTokenAndHeader`, which runs only when it issues a new token cookie. So the first form page a
visitor opens has the header, and later ones can be framed by another site. The sign-in page showed no difference
in the replay because it is where the cookie is issued. The `antiforgery-failure-status` recipe already named the
fix (step 3), but it was a hand step.

## Decision

- When a view calls `@Html.AntiForgeryToken()` and no source sets `AntiForgeryConfig.SuppressXFrameOptionsHeader = true`,
  `global-asax-program` replaces the registered `IAntiforgery` in Program.cs with `MvcAntiforgery`.
  - The registration comes after `AddControllersWithViews`, which registers ASP.NET Core's own.
  - The wrapped implementation is created from that registration's implementation type, because `DefaultAntiforgery`
    is internal.
- `MvcAntiforgery` passes every call through. After `GetAndStoreTokens`, it sets `X-Frame-Options: SAMEORIGIN` when the
  options don't suppress it, the response has not started and the header is not already there.
- A note says so. It also says the header now comes with the token that ASP.NET Core adds on its own to POST forms
  (`Html.BeginForm`, the form tag helper), where MVC 5 rendered none. That page already differs, because it gains the
  token and no-cache headers. Sending the header there too is the safe side.

## Consequences

- Scratch run of the migrated static-context on Kestrel, sign-in page requested three times with one cookie jar:
  every response had `X-Frame-Options: SAMEORIGIN`. With the wrapper's registration removed, the second response
  (cookie reused) had none.
- Eval: no changes against the baseline (0 regressions, 0 better). Every entry that built before still builds,
  including the template apps whose views render tokens.
- A framing policy that IIS sent (`<customHeaders>` in Web.config) is not carried. The wrapper does not overwrite a
  header the app sets itself in ASP.NET Core.
- Corpus CI (quelvo-corpus #46, run 47966618641, quelvo at 2e8eb8a): the 4 missing `X-Frame-Options` differences are
  gone in both replays, and nothing new appears. Meaningful differences go from 71 to 67 (recorded run) and from 34
  to 30 (scripted run).
