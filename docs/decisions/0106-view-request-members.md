# 0106: A view's own `Request` moves to `Context.Request`

Date: 2026-12-07

## Context

This is the fourth slice toward building `synthetic-fat-controller` (ADRs 0103 to 0105). The unmasked build had 3
`CS0103: The name 'Request' does not exist` errors in `Views/WorkOrders/Index.cshtml`.
- MVC 5's `WebViewPage` had a `Request` property.
- ASP.NET Core's `RazorPage` has `Context` and `User`, but no `Request`.

Across the corpus's views, the page's own `Request` is used for five members:
- `RawUrl` ×5
- `IsAuthenticated` ×5
- `QueryString[...]` ×6
- `Path` ×2
- `Cookies[...]` ×2

Most are in NuGetGallery's web project.

## Decision

- **A new codemod, `view-request-members`,** runs on `.cshtml` files after `conditional-boolean-attribute`. It rewrites
  the exact matches:
  - `Request.QueryString[k]` → `(string)Context.Request.Query[k]`. The cast keeps `NameValueCollection`'s meaning:
    null when missing, and comma-joined when repeated (ADR 0097).
  - `Request.RawUrl` → `Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedPathAndQuery(Context.Request)`. It is
    written out in full, so the view needs no new `@using`.
  - `Request.IsAuthenticated` → `(User.Identity?.IsAuthenticated == true)`. That is System.Web's check: a user, with an
    identity, that is authenticated.
  - `Request.Path` → `(Context.Request.PathBase + Context.Request.Path).Value`. System.Web's path included the
    application's own path, which ASP.NET Core splits out as `PathBase`.
  - `Request.Cookies[k].Value`, and `Request.Cookies[k]` compared with `null` → `Context.Request.Cookies[k]`, which is
    the value itself.
- **Implicit expressions.** After `@`, the replacement is wrapped in parentheses so Razor reads all of it.
- **Left:**
  - `@@Request...`, which is text.
  - Another object's `Request`, and a longer name.
  - A view that declares its own `Request`.
  - Members without an exact match (`Url`, `PathInfo`, a cookie used as an `HttpCookie`), which fail to compile.

## Consequences

- `quelvo eval --baseline` against the ADR 0105 baseline: 0 regressions and no error change. Fat-controller's
  `ChildActionOnly` errors still mask the rest. Its step count goes from 13 to 14, and the baseline is regenerated.
- The unmasked fat-controller build goes from 7 errors to 4. The 3 view `Request` errors are gone. Left:
  - `Html.Action`
  - `Session` ×3
- The codemod was run over every view in the corpus. It made 20 rewrites, all checked by hand: 17 in 8 NuGetGallery
  views and 3 on 2 lines of fat-controller. That is every use counted above. `(User.Identity?.IsAuthenticated == true)` keeps its parentheses even inside an
  `if (...)`, because the same text has to be right after `!`.
- Wide tier: NuGetGallery changes 8 files and synthetic changes 1, each alone and chained. eShopModernizing changes
  nothing. All three pass.
