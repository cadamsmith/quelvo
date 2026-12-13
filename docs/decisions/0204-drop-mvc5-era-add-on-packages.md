# 0204: Drop the MVC 5-era add-on packages that bring MVC 5 back

Date: 2026-12-12

## Context

ADR 0202 traced the CS7069 errors in the six apps in scope ("Reference to type 'X' claims it is defined in
'System.Web'"). 618 of the 1,425 come through MVC 5's own assemblies. `package-map` already drops
`Microsoft.AspNet.Mvc`, `Microsoft.AspNet.WebPages` and `Microsoft.AspNet.Razor`, but other packages restore them again
as dependencies:

- **SmartStoreNET:** `FluentValidation.Mvc5` (MVC 5); `BundleTransformer.*` (Web Optimization); and
  `Microsoft.AspNet.Razor.de` and `Microsoft.AspNet.WebPages.de`, localized satellites that depend on their parents.
- **Bonobo:** `Unity.Mvc` (MVC 5), `SpecsFor.Mvc` in the tests (MVC 5 and MVC Futures), `Microsoft.AspNet.Mvc.Futures`
  and `MvcCheckBoxList`.
- **UCD Purchasing and UCD CRP:** `Microsoft.AspNet.Mvc.Futures`, `Mvc4Futures` (through `MvcContrib.Mvc5`),
  `MvcContrib.*` and `DataAnnotationsExtensions.MVC3`. Also `UcdArch.Mvc`, UC Davis's own toolkit, which depends on
  MVC 5.1.1.
- **NuGet Gallery:** `Microsoft.AspNet.WebHelpers`, `Microsoft.AspNet.WebPages.Data` and
  `Microsoft.AspNet.WebPages.WebData` (Web Pages).

None of these add-ons has an ASP.NET Core build. While restored, every use of them is a CS7069 error behind a compiled
reference, which no source codemod can reach.

## Decision

- **`package-map` drops them.** That covers MVC Futures (`Microsoft.AspNet.Mvc.Futures`, `Mvc4Futures`,
  `Mvc3Futures`), MvcContrib's packages, `Unity.Mvc`/`Mvc3`-`Mvc5`, `FluentValidation.Mvc3`-`Mvc5`,
  `DataAnnotationsExtensions.MVC3`, `MvcCheckBoxList`, `SpecsFor.Mvc`, the Web Helpers and WebMatrix data packages, and
  `BundleTransformer.*`. Their uses then fail in source where they are, as causes a codemod or a person can take on.
  Dropping changes no behavior silently, since nothing that used them compiles.
- **A localized satellite of a dropped package goes with it.** For example `Microsoft.AspNet.Razor.de` or
  `Microsoft.AspNet.Mvc.zh-Hans`: an id that is a dropped id plus a culture suffix.
- **Not replaced, by choice:**
  - `FluentValidation.Mvc5` is not mapped to `FluentValidation.AspNetCore`, which would need FluentValidation itself
    raised from 7 to 11, with API changes;
  - `Unity.Mvc` is not mapped to `Unity.Microsoft.DependencyInjection`, which belongs with the startup rewrite.
- **`UcdArch.Mvc` is not dropped.** It is an app's own toolkit (the `shared-toolkit` shape), so the way out is to port it
  as a package, as ADR 0102 does. Its source is not in quelvo-corpus; adding it is the owner's decision.
- **`BundleTransformer`'s Sass and autoprefixing have no DragonBundles counterpart.** Filed as
  cadamsmith/dragon-bundles#154.

## Consequences

- **Eval: 0 regressions, 0 better, 0 new.** The baseline is regenerated.
- **CS7069 in the six apps falls from 1,425 to 1,170.**
  - MVC 5's assemblies are gone from Bonobo and SmartStoreNET. What remains of them (528) is UCD's, through
    `UcdArch.Mvc`.
  - `RouteValueDictionary (in a compiled reference)`, 915 errors in 4 apps, leaves the bar.
- **The bar goes from 4,204 shared errors to 3,892,** and from 78 causes to 83: dropped add-ons show up as their own
  missing types.
- **481 CS7069 errors are still untraced, most in SmartStoreNET's Razor views.** SmartStoreNET no longer restores
  MVC 5, so they come from something else.
