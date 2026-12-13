# 0103: Boolean attributes written as C# in a tag become conditional attributes

Date: 2026-12-07

## Context

`synthetic-fat-controller` had 3 eval errors after ADR 0102. Building a migrated copy by hand, with the 2 masking errors
patched, showed 10 more behind them, so the entry is about six slices from building:
- `Session` ×3
- `Server` ×2
- `Request` in views ×3
- `Html.Action`
- `HttpStatusCodeResult`

The first masking error is RZ1031 in `Views/WorkOrders/Index.cshtml`:

```cshtml
<option value="AllOpen" @(Request.QueryString["status"] != null || ... ? "selected" : "")>
```

On ASP.NET Core, the `option` element is a tag helper's target, and Razor refuses C# in its attribute list. MVC 5
accepted it on every element.

## Decision

- **A new codemod, `conditional-boolean-attribute`,** runs on `.cshtml` files after `html-partial-async`. It rewrites
  `@(cond ? "name" : "")` to `name="@(cond)"`.
  - The empty branch may be `""`, `null` or `string.Empty`.
  - With the branches the other way round, the result is `name="@(!(cond))"`.
- **The meaning is the same.** A Razor attribute whose only value is a `bool` renders `name="name"` when true and is
  left out when false. This was checked in a scratch ASP.NET Core app:
  - The generated code passes the value through `AddHtmlAttributeValue` on the `option` tag helper, and through
    `WriteAttributeValue` on a plain `input`.
  - The rendered page had `selected="selected"` or no attribute, and the same for `checked`.
  - MVC 5 wrote a bare `selected`. That is the same HTML, but a text diff will see it.
- **It applies only when:**
  - `name` is an HTML boolean attribute: `selected`, `checked`, `disabled`, `readonly`, `multiple`, `hidden`,
    `required`, `autofocus`, `novalidate` or `open`.
  - The whole `@( … )` parses as that conditional.
  - It stands directly in a start tag's attribute list, not in a quoted value or in text.
  - The tag does not already have the attribute.
- It rewrites the same shape on plain elements too, where it is not an error. The output renders the same, so one
  rule covers both.

## Consequences

- `quelvo eval --baseline` against the ADR 0102 baseline: 0 regressions and 1 better. The total goes from 198 to 197.
  - `synthetic-fat-controller` goes from 3 errors to 2. The `ChildActionOnly` errors are left, and they still mask the
    rest.
  - Once the child action is gone, the eval should show the hidden errors. The rewritten condition still reads
    `Request.QueryString`, which is one of them (CS0103 in a view).
  - The count will rise when that happens. That is not a regression under the per-stage rule (ADR 0082).
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - NuGetGallery: 3 projects change, each alone and chained. Running the codemod over every view in the corpus found
    3 rewrites in NuGetGallery: a radio `checked` in `ListPackages`, `autofocus` in `_SearchBar`, and an `option`
    `selected` in `ApiKeys`. The `autofocus` value is `dynamic` (`ViewBag.AutofocusSearch == true`); Razor tests for a
    `bool` at run time, so it renders the same.
  - synthetic: 1 project changes. It is fat-controller's `option` and its `checked` checkbox, which was not an error.
  - eShopModernizing: nothing changes.
