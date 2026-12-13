# 0107: Simple child actions become view components

Date: 2026-12-07

## Context

This is the fifth slice toward building `synthetic-fat-controller` (ADRs 0103 to 0106). Its `HomeController.NavSummary`
is a `[ChildActionOnly]` action that `_Layout` renders with `@Html.Action("NavSummary", "Home")`. ASP.NET Core has
neither. The two `ChildActionOnly` errors are declaration-level, and they kept the compiler from reporting the rest of the app's errors.

The corpus has 1 child action and 1 `Html.Action` call, both in fat-controller. Child actions are still a standard MVC 5
pattern, and deleting the attribute is wrong: the action becomes a public URL (ADR 0088).

## Decision

- **A new project codemod, `child-action-view-component`,** runs after `server-mappath` and before
  `gone-namespace-usings`. It moves a child action to `ViewComponents/<Name>ViewComponent.cs`, in the controller's
  namespace and with the controller file's usings:
  - The method becomes `public IViewComponentResult Invoke()` with the same body.
  - `return PartialView("_X")` (or `PartialView()`, the action's own name) becomes
    `return View("~/Views/<C>/_X.cshtml")`, or `~/Views/Shared/...`. Those are the folders MVC 5 searched, in that
    order. The view keeps its path, so nothing else that renders it changes.
  - A controller field set with `new T()` becomes a local set the same way. MVC 5 made a new controller for each child
    action, so each render already had its own. The local is `using var` when the controller's `Dispose` disposes the
    field.
  - The action is deleted from the controller.
  - `@Html.Action("A", "C")`, with two literals that name a moved action, becomes `@await Component.InvokeAsync("A")`.
- **Left, with a note:**
  - Any other attribute: `[OutputCache]` and `[Authorize]` ran on child actions, and view components run no filters.
  - Parameters, and anything other than a public block-bodied method.
  - A base type other than `Controller`, whose members a syntax check cannot see.
  - A body that uses `this`, the controller's other members, or members a view component lacks (`Response`,
    `Session`, `Json`, redirects and so on).
  - Any return that is not `PartialView("name")` or `PartialView("name", model)`. A single argument may be a name or a
    model, and the syntax does not say which.
  - A view in neither folder, an area, and a component name already taken.
  - Another call to a moved action (no controller name, route values, `RenderAction`). It is left, and noted.
- **Checked beyond the build.** The component name, the `InvokeAsync` argument and the view path are strings, so a
  wrong one compiles. A test asserts they agree. A scratch .NET 10 app rendered such a component from a layout:
  - `View("~/Views/Shared/_Nav.cshtml")` resolved.
  - The partial saw the component's own `ViewBag` values, not the page's.
  - `Url.Action` and a model also worked.

## Consequences

- `quelvo eval --baseline` against the ADR 0106 baseline: 0 regressions. `synthetic-fat-controller` is classed
  "same", because it still fails at build:
  - its 2 masking `ChildActionOnly` errors are gone;
  - its 3 `Session` errors show, which are what the unmasked builds of ADRs 0103 to 0106 left;
  - the corpus total goes from 197 to 198, and the baseline is regenerated.
- The generated `NavSummaryViewComponent` and the `_Layout` call were read by hand.
- Wide tier: synthetic changes 1 project, alone and chained; NuGetGallery and eShopModernizing change nothing. All three
  pass.
- Session is the last error in fat-controller, and its approach is the owner's to choose.
