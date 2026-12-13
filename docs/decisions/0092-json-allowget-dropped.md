# 0092: `Json(data, JsonRequestBehavior.AllowGet)` becomes `Json(data)`

Date: 2026-12-07

## Context

After ADR 0091, `synthetic-fenwick-permits` reports `JsonRequestBehavior` three times, all in its
`LookupController`. ASP.NET Core has no `JsonRequestBehavior`:
- MVC 5's `Controller.Json` refused GET requests (it threw) unless given `JsonRequestBehavior.AllowGet`. That was a
  guard against JSON hijacking in old browsers.
- ASP.NET Core's `Controller.Json(object)` answers any verb.

So `AllowGet` asks for what ASP.NET Core already does. Across the corpus the two-argument `Json(data, AllowGet)` form is
by far the most common. `synthetic-fat-controller` and `-static-context` have more of these calls, hidden today behind
other errors. NuGetGallery adds its own three-argument `Json(HttpStatusCode, object, JsonRequestBehavior)` on a base
controller, and its tests read `result.JsonRequestBehavior`.

## Decision

- **`mvc-api-moves` drops the second argument** of `Json(data, JsonRequestBehavior.AllowGet)` (or `this.Json(...)`),
  when it is in an instance member of a controller. The enum may be written bare or as `System.Web.Mvc.`.
- The call is left alone in these cases:
  - **`DenyGet`.** MVC 5 refused a GET there and ASP.NET Core would answer it. Whether to add `[HttpPost]` is a decision
    about the API, not a rename.
  - **Other overloads and named arguments.** These are the three- and four-argument MVC 5 overloads with a content type
    or encoding, and calls with a named argument. ASP.NET Core has no matching overload.
  - **A file that declares a `Json` method of its own.** The call may be to that method.
  - **Code outside a controller's instance members.**
  - **`new JsonResult { Data = ..., JsonRequestBehavior = ... }`.** It also needs `Data` renamed to `Value`. That is a
    separate rewrite and is not done here.

## Consequences

- `quelvo eval --baseline` against the ADR 0091 baseline: 0 regressions and 1 better. The total goes from 218 to 215.
  - `synthetic-fenwick-permits` goes from 6 errors to 3. The three `JsonRequestBehavior` errors are gone and no new
    errors were reported.
  - What remains is the `IHtmlString` errors from the net48 platform package (ADR 0084), which assets has too.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes with unchanged counts. Every file with such a call
  already had a `using System.Web.Mvc;` that the codemod rewrote.
- Run over each folder's `.cs` files, `mvc-api-moves` takes `JsonRequestBehavior.AllowGet` from:
  - 45 to 1 in synthetic. The one left is a `JsonResult` initializer in static-context's `RoleFilters`.
  - 43 to 27 in NuGetGallery. Left: test assertions, `JsonResult` initializers, and calls to its own three-argument
    `Json`.
- An action that relied on MVC 5 refusing GET when it passed no behavior is not changed here. That code had no
  `JsonRequestBehavior` to find. The json-casing-and-dates recipe says to add `[HttpPost]` where refusing GET matters.
