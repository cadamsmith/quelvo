# Child actions to view components

## Detect

- `@Html.Action(...)` / `@Html.RenderAction(...)` in Razor views.
- `[ChildActionOnly]` on controller actions.

## Steps

1. The `child-action-view-component` codemod moves the simple ones
   ([ADR 0107](../docs/decisions/0107-child-actions-to-view-components.md)): no parameters, no other attributes, a plain
   `Controller` base, and a body that uses only `ViewBag`, statics and fields set with `new T()`. The component is
   `ViewComponents/<Name>ViewComponent.cs`, its view stays where it was (`View("~/Views/…")`), and
   `@Html.Action("Name", "Controller")` becomes `@await Component.InvokeAsync("Name")`. It notes each one it leaves.
2. For the rest, create a view component by hand with the same inputs and the same view.
3. Replace the call site with `@await Component.InvokeAsync(...)` or the `<vc:...>` tag helper.
4. Optionally move the partial view to `Views/Shared/Components/{Name}/Default.cshtml`.
5. Remove the child action from the controller.

## Gotchas

- Child actions ran the full MVC pipeline, including action filters (`[Authorize]`, `[OutputCache]`); view components do not.
- Do not just delete `[ChildActionOnly]` to make the build pass: on ASP.NET Core the action becomes a public URL that
  answers with a fragment of the page, and `@Html.Action` still does not exist
  ([ADR 0088](../docs/decisions/0088-authorization-attribute-usings.md)).
- A view component's name, its `InvokeAsync("…")` argument and its view path are strings: a wrong one builds and fails
  only when the page renders.
- Other Razor differences travel with this work: some HTML helpers differ and antiforgery setup changes.
- Unobtrusive validation wiring changes; client-side validation can silently stop working.
- Code that read `ControllerContext.ParentActionViewContext` or route data of the parent needs explicit parameters.

## Verify

- Replay compares the rendered HTML of every page that used a child action.
- Check forms on those pages for the antiforgery token and validation attributes (`data-val-*`).
