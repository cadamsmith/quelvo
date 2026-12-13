# 0044: `Views/Web.config` becomes `_ViewImports.cshtml`; only session reads a view prints become `GetString`

Date: 2026-11-28

## Context

Codemod rank 8 in #26 (eShop MVC log entry 10). MVC 5 views get their namespaces from the Razor `<namespaces>` list
in `Views/Web.config`. ASP.NET Core does not read that file, so views that use a type from the app's own namespaces,
or `HtmlString`, fail to compile. The hand migration replaced it with `Views/_ViewImports.cshtml` holding the app's
namespaces, `Microsoft.AspNetCore.Html`, `Microsoft.AspNetCore.Http` and the MVC tag helpers, and deleted the
`Web.config`. It also rewrote the layout's `HttpContext.Current.Session["X"]` to `Context.Session.GetString("X")`, and
changed the code that writes the session to store a string.

The corpus has 15 `Views/Web.config` files, each in a folder named `Views`: the main one, `Areas/X/Views`, and NuGet
Gallery's `Branding/Views`. Most hold only what the MVC 5 template puts there. NuGet Gallery's three also set a custom
`pageBaseType`, list `Microsoft.Web.Helpers`, and carry Web Forms `system.web/pages` settings and handlers. The legacy
views read the session in 6 views: 5 print the value (eShop's layout, the template family's 4 `_LoginPartial`s), and
one assigns it to a `var` and compares it with `null` (the fat-controller app).

`ISession` on ASP.NET Core stores strings, integers and bytes, not objects. `Session["X"]` returns `object`;
`GetString("X")` returns `string`. Where the value is only printed that is the same text, as long as the writer stores
a string. Anywhere else (a cast, a comparison, `var`), the rewrite would still compile but could mean something else.

## Decision

`views-webconfig-to-viewimports` is a project codemod (`IProjectCodemod`, ADR 0017): it reads one file, writes
another and deletes the first.

- Every `Web.config` (any case) directly in a folder named `Views`, with a `system.web.webPages.razor` section and no
  `_ViewImports.cshtml` beside it, becomes a `_ViewImports.cshtml` in the same folder. On ASP.NET Core each views tree
  (`Views`, `Areas/X/Views`) has its own imports, as each had its own `Web.config`.
- The file has the `<namespaces>` list in order, with `<remove>` and `<clear>` applied and duplicates dropped, minus
  `System.Web*`, `Microsoft.Web.Helpers` and `Microsoft.Web.Mvc`. Then `Microsoft.AspNetCore.Html`,
  `Microsoft.AspNetCore.Http` and `@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers`, as in the hand fix.
  `Microsoft.AspNetCore.Mvc` and `.Rendering` are left out: Razor imports them by itself.
- The `Web.config` is deleted. A note lists what it held beyond the template (`webpages:Enabled`, the
  `BlockViewHandler`, the compilation assemblies), and any dropped namespace outside the template's five.
- A `pageBaseType` other than `System.Web.Mvc.WebViewPage` gets a note, not an `@inherits`: the base class has to be
  rewritten onto `RazorPage<TModel>` first.
- In a `.cshtml` outside `App_Code`, `HttpContext.Current.Session["X"]` and `Session["X"]` with a plain string key
  become `Context.Session.GetString("X")` only where the view prints the value: right after `@` (and not followed by a
  member access, index or call), or as a whole interpolation hole `{...}`. Each rewritten view gets a note that the
  writer must use `SetString`. Every other read is left alone with a note. A rewritten view that no
  `_ViewImports.cshtml` above it gives `Microsoft.AspNetCore.Http` gets the `@using` at its top.

## Consequences

- On the corpus it writes 15 `_ViewImports.cshtml` files and deletes the 15 `Web.config` files. It rewrites the
  session reads in 5 views and leaves 1 with a note. On eShop MVC the result matches the hand fix, apart from its
  comment and the WebOptimizer tag helper, which comes with the bundling step. NuGet Gallery gets 9 notes: for each of
  its three folders, the dropped `Microsoft.Web.Helpers`, the custom base type, and its extra sections.
- The wide tier runs it on all 12 apps, alone and chained, with no failures.
- The tag helpers change output: a `<form method="post">` now renders an antiforgery hidden field. That is what the
  hand migration shipped, and replay fills in each target's own antiforgery token (ADR 0030), but the extra field and
  any other tag-helper differences can show up in replay diffs.
- The code that writes the session is not touched. `Session["X"] = value` in a controller fails to compile on
  ASP.NET Core, which is loud. The silent case is a writer moved to `SetInt32` or `Set` while the view now reads it
  with `GetString`. The note on each rewritten view points at that.
- A folder that already has a `_ViewImports.cshtml` keeps its `Web.config`, so a half-done hand migration is left as
  it is. Running the codemod twice changes nothing.
