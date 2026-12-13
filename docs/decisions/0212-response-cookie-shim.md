# 0212: Response.Cookies[name] goes through a shim

Date: 2026-12-12

## Context

After ADR 0211, NuGetGallery.Core's last two errors were `response.Cookies[cookieName].Expires = ...` and
`.Domain = ...` (CS0021): ASP.NET Core's `IResponseCookies` has no indexer. NuGetGallery.Core holds back 14 projects.
The owner kept ADR 0201's bar and chose to measure what compiling it reveals before reviewing that bar (decided on #298,
2026-12-12). The same indexer appears in Umbraco.Web (3 files) and NuGet Gallery's `CookieTempDataProvider`.

System.Web's indexer returned the response's cookie of that name, adding an empty one if it wasn't there. Code then set
its properties; an `Expires` in the past deleted the cookie in the browser. The cookie went out with the headers.
Rewriting each statement as its own `Append` would send two `Set-Cookie` headers for one cookie, the second without the
expiry, so a statement-by-statement rewrite is wrong.

## Decision

- **`response-cookie-shim`** rewrites `X.Cookies[name]`, for a receiver whose name ends in `Response` (any case), to
  `ResponseCookie.For(X, name)`.
  - The project gets `ResponseCookie.cs`, an `internal` class in its root namespace.
  - It holds one cookie per name per request, in `HttpContext.Items`, with names compared ignoring case as System.Web
    did, and appends them all from `OnStarting`. So properties set across several statements become one `Set-Cookie`.
  - It never gives null, like System.Web's indexer.
- **Request cookies are left alone.** ASP.NET Core's request indexer exists and returns the value.
- **Checked in a scratch app** on the fixture: expiring a cookie with a domain gives
  `_ga=; expires=Mon, 01 Jan 2001 05:00:00 GMT; domain=.example.org; path=/`. No header is sent when the request had
  no such cookie.
- **Accepted differences:**
  - The date is in ASP.NET Core's format (`01 Jan 2001`, not `01-Jan-2001`). Browsers read both.
  - There is no `SameSite` attribute unless the code sets one.
  - A cookie touched after the response has started throws, where System.Web dropped it silently.
- **Not covered:** the cookie's subkeys (`Values`). Code that uses them fails to compile, at that line.

## Consequences

- **NuGetGallery.Core compiles.** It is the first core library among the six common-shapes apps to do so.
- **What that revealed:**
  - Two projects behind it now compile far enough to show their errors. NuGetGallery.Services has 25 (MEF
    `CompositionContainer`, `ScriptIgnore`, `IHttpModule`, `HandleErrorAttribute`, Web Pages helpers). NuGetGallery.Core.Facts
    has 26 (`ServerVariables` and `IPrincipal` in test mocks, `HttpCookie`).
  - NuGetGallery.Services now holds back the rest: 12 projects, down from 14, with 2,716 hidden errors, down from
    2,770.
- **Eval:** 0 regressions; baseline regenerated.
- **The bar:** still 208 causes and 9,184 errors. Test-project errors in it fell from 1,035 to 1,017.
