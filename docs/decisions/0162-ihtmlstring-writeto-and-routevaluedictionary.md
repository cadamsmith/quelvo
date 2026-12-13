# 0162: IHtmlString classes get WriteTo, and RouteValueDictionary moves to Microsoft.AspNetCore.Routing

Date: 2026-12-10

## Context

The owner picked this batch through two rounds of questions: deterministic leftovers only, one PR, and two fixes.

- **`IHtmlString` classes.** MVC 5's `IHtmlString` had one member, `ToHtmlString()`. `ihtmlstring-to-ihtmlcontent`
  (ADR 0098) moves a library's `IHtmlString` to ASP.NET Core's `IHtmlContent`, but a class that implemented it then
  fails with CS0535: `IHtmlContent` needs `WriteTo(TextWriter, HtmlEncoder)`. SmartStore.Core's `LocalizedString` is
  one. A web project's class keeps `IHtmlString`, since ADR 0098 covers libraries only. Six corpus classes implement
  it: five in SmartStoreNET (`LocalizedString`, `LocalizedValue`, `HtmlAttribute`, `ComponentRenderer`,
  `ComponentBuilder`) and NuGet Gallery's `TreeView<T>`.
- **`RouteValueDictionary`.** SmartStore.Core's `RouteInfo`, `IConfigurable` and two type converters use
  `System.Web.Routing` for `RouteValueDictionary` only. ASP.NET Core has a type of the same name in
  `Microsoft.AspNetCore.Routing`: a string-keyed dictionary with case-insensitive keys, built from an anonymous object
  or a dictionary, as in MVC 5.

## Decision

- **A new codemod, `ihtmlstring-writeto`,** runs after `mvc-api-moves`. It acts on a class whose base list names
  `IHtmlString` or `IHtmlContent`, has a parameterless `string ToHtmlString()`, and has no `WriteTo`:
  - an `IHtmlString` base becomes `IHtmlContent`;
  - `WriteTo(TextWriter writer, HtmlEncoder encoder)` goes after `ToHtmlString` and writes `ToHtmlString()` as it is.
    **The owner chose raw over encoded:** `IHtmlString` meant the string was HTML already, MVC 5 wrote it unencoded,
    and encoding it would double-encode every class that returns markup.
  - `ToHtmlString()` stays, so its callers keep working.
- **A new codemod, `route-value-dictionary`,** runs after it. In a file whose only `System.Web.Routing` type is
  `RouteValueDictionary` (by `gone-namespace-usings`' list of that namespace's types), the using becomes
  `Microsoft.AspNetCore.Routing`. A file that also names `RouteData`, `RouteCollection` or another type keeps its
  using, so the error points there. `System.Web.Routing.RouteValueDictionary` written out is rewritten in any file.

## Consequences

- **Eval against the ADR 0161 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  `smartstore-net` goes from 179 distinct errors to 170, with no new ones. The 4 `System.Web.Routing` and 2
  `RouteValueDictionary` errors in `RouteInfo`, `IConfigurable` and the two type converters are gone, and so is
  `LocalizedString`'s CS0535. The other five `IHtmlString` classes are in projects the build doesn't reach yet.
