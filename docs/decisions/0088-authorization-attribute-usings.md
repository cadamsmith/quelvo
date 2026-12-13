# 0088: `mvc-api-moves` adds `Microsoft.AspNetCore.Authorization` for `[Authorize]` and `[AllowAnonymous]`

Date: 2026-12-07

## Context

After ADR 0087, two eval entries still failed on MVC 5 authorization attributes:

- **`synthetic-fat-controller`**: `[Authorize(Roles = Access.ManagerRole)]` on `AdminController`, and
  `[ChildActionOnly]` on `HomeController.NavSummary`, which the layout renders with `@Html.Action("NavSummary", "Home")`.
- **`synthetic-static-context`**:
  - `[AllowAnonymous]` on four actions.
  - `Filters/RoleFilters.cs`: `RoleOnlyAttribute`, a subclass of MVC 5's `AuthorizeAttribute`. It overrides
    `AuthorizeCore` and `HandleUnauthorizedRequest`, which renders a `Forbidden` view, or a JSON 403 for AJAX.
  - Its subclasses `StaffOnly`, `ManagerOnly` and `AdminOnly` are used on actions: the 12 `CS0616` errors.

ASP.NET Core keeps `[Authorize]` (with `Roles`, without `Users`) and `[AllowAnonymous]` in
`Microsoft.AspNetCore.Authorization`. `mvc-api-moves` rewrites `using System.Web.Mvc;` to `Microsoft.AspNetCore.Mvc`,
which does not hold them, so the attributes stopped resolving.

## Decision

- **`mvc-api-moves` adds `using Microsoft.AspNetCore.Authorization;`** after the `Microsoft.AspNetCore.Mvc` using it
  writes for `System.Web.Mvc`. This happens when the file has an `[Authorize]` or `[AllowAnonymous]` attribute and does
  not import the namespace already. This is the cheapest lever: the attributes mean the same thing, and `Roles` keeps its
  meaning.
- **It does not add the using when:**
  - **An `[Authorize]` names `Users`.** ASP.NET Core has no such property. The error stays visible, and the recipe says
    to write a policy instead.
  - **The file subclasses `AuthorizeAttribute`.** With the using, the base class would resolve to ASP.NET Core's,
    which has no `AuthorizeCore` or `HandleUnauthorizedRequest` to override. That trades the 12 `CS0616` errors for
    `CS0115`/`CS0246` errors on the overrides, and fixes nothing. Turning the subclasses into authorization policies is
    a design change (its own requirement, handler, and access-denied response), so it is documented in the
    forms-auth-to-cookie-auth recipe, not rewritten.
- **`[ChildActionOnly]` is left alone.** Deleting it would compile, but on ASP.NET Core the action would become a public
  URL. The layout's `@Html.Action` would still be missing too. The fix is a view component (the
  child-actions-to-view-components recipe), a later slice.

## Consequences

- `quelvo eval --baseline` against the ADR 0087 baseline: 0 regressions, 2 better, 0 new errors.
  - `synthetic-fat-controller` goes from 5 errors to 3. Left: `ChildActionOnly` (two errors) and the Razor `RZ1031`.
  - `synthetic-static-context` goes from 33 to 25: the `AllowAnonymous` errors on four actions in two controllers.
  - Across all ten entries the total goes from 228 to 218.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes with the same counts as `main`. The files that gain
  the using were already counted as changed by this codemod.
- static-context's 12 `CS0616` errors remain until its role attributes are rewritten as policies by hand or by a later
  slice.
