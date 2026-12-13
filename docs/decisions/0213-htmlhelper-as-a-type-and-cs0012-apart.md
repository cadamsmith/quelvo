# 0213: HtmlHelper as a type becomes IHtmlHelper; CS0012 is kept apart and traced like CS7069 (revises ADR 0202)

Date: 2026-12-12

## Context

After ADR 0212, the owner chose to work the bar's largest shared causes first, starting with `HtmlHelper`: 705 errors
in all six common-shapes apps (decided on #298, 2026-12-12). Broken down, those errors come from two places:

- **448 (SmartStoreNET) are CS0012:** "The type 'HtmlHelper' is defined in an assembly that is not referenced
  (System.Web.Mvc)". They come from `Telerik.Web.Mvc.dll`, a vendor DLL built on MVC 5 that SmartStore keeps in `lib/`.
  Its views call `Html.Telerik()` 126 times in 105 views. No source codemod can fix a compiled reference. ADR 0202
  already keeps CS7069 (a compiled reference that claims a System.Web type) apart for that reason.
- **The rest are in source.** `mvc-html-helpers` (ADR 0161) changed only an extension's `this HtmlHelper` receiver.
  `HtmlHelper` as any other type stayed: parameters (SmartStore's block handlers, called with a view's `Html`), fields
  and properties (component builders), locals. So did MVC 5's static members, such as
  `HtmlHelper.AnonymousObjectToHtmlAttributes`: the name doesn't resolve once `System.Web.Mvc` is gone.

## Decision

- **`mvc-html-helpers` rewrites `HtmlHelper` and `HtmlHelper<T>` in any type position to `IHtmlHelper`,** in files that
  import `System.Web.Mvc`, as it does for receivers. Views pass `IHtmlHelper`, so a parameter typed with the concrete
  class would not accept it.
- **Left alone:** a base type, `new HtmlHelper(...)` and `typeof(HtmlHelper)`. These need MVC 5's class itself, so they
  keep failing to compile where they are.
- **A static member ASP.NET Core's `HtmlHelper` also has** (`AnonymousObjectToHtmlAttributes`, `ObjectToDictionary`,
  `GetFormMethodString`, the validation CSS class names) gets `using Microsoft.AspNetCore.Mvc.ViewFeatures;`. Others,
  such as `ClientValidationEnabled`, are left.
- **The bar keys CS0012 like CS7069,** as `Type (in a compiled reference)`. This revises ADR 0202, which listed
  CS0012 among the source causes. The owner chose it on 2026-12-12, on the same ground ADR 0202 gave for CS7069: the
  compiler raises CS0012 only from a compiled reference's metadata, so no source codemod can fix it.
- **CS0012 is traced like CS7069.** The hidden-error measurement finds the compiled reference each one comes through,
  using the assembly the message asks for (`System.Web.Mvc`), and stores the counts per reference in
  `Hidden.UnreferencedAssemblyReferences`. `quelvo eval` prints them per entry, next to the CS7069 line. Replacing
  Telerik's grid is a vendor-library question for SmartStore; it is not a codemod.

## Consequences

- **The bar moves for two separate reasons,** measured apart:
  - **Re-keying the old baseline alone (measurement):** 208 causes and 9,184 errors → 207 and 8,551. The 633 errors
    removed are all CS0012; `HtmlHelper` goes from 705 to 257.
  - **The codemod (fix):** 207 causes and 8,551 errors → 208 and 8,368, so 183 fewer errors and one newly revealed
    cause. `HtmlHelper` goes from 257 to 55, still in all six apps.
- **The CS0012 trace:** in SmartStoreNET, 474 come through `Telerik.Web.Mvc.dll` and 156 can't be traced. Elsewhere,
  1 comes through `LightInject.WebApi.dll` and 10 can't be traced.
- **Telerik stays a separate cause.** The owner chose not to plan a Telerik replacement for now (2026-12-12).
- **What `HtmlHelper` has left:** 43 CS0246 errors (Orchard 21, Umbraco 11, BlogEngine 7, one each in three others).
  Corrected on 2026-12-12 by ADR 0214: they are not files the codemod misses. Most are `new HtmlHelper(...)` (Orchard
  and Umbraco, largely in tests), which the codemod leaves to fail on purpose. BlogEngine's 7 are Web Pages'
  `HtmlHelper` (`System.Web.WebPages.Html`) in Razor helpers that render Web Forms controls.
- **Eval:** 0 regressions; Orchard 1.10 better; baseline regenerated.
