# 0230: WebGrid shim, ported from ASP.NET Web Stack under Apache-2.0

Date: 2026-12-13

## Context

`System.Web.Helpers.WebGrid` renders a sortable, pageable HTML table from a view. ASP.NET Core has no such type. In the
corpus only Bonobo uses it, in 6 views: commit, tag and history lists with a pager, and the repository, team and user
lists with sortable headers. Its source is in [aspnet/AspNetWebStack](https://github.com/aspnet/AspNetWebStack),
licensed under Apache-2.0. That repository has no `NOTICE` file.

ADR 0225 allows third-party code in an app when it is MIT licensed, or as permissive, and needs the owner's decision
for any other licence. On 2026-12-13 the owner chose to port WebGrid under Apache-2.0 (#37, Bonobo end to end).
Apache-2.0 is permissive, but it adds duties: the licence travels with the code, and modified files carry a notice
saying they were changed.

The grid's renderer is a Razor file with `@helper`s, which ASP.NET Core does not have. The repository also has the
C# generated from it, which is what shipped in `System.Web.Helpers.dll`. That C# has the exact text the grid writes.

## Decision

- **Apache-2.0 code may be written into an app**, on the same terms as MIT in ADR 0225. Each file keeps the copyright
  line and the licence text, and says where it came from and what Quelvo changed. Any other licence still needs the
  owner's decision.
- **`web-grid-shim`** (a project codemod, after `views-webconfig-to-viewimports`) writes `SystemWebHelpers.cs` in
  `{RootNamespace}.SystemWebHelpers`. That file holds `WebGrid`, `WebGridColumn`, `WebGridRow`, `WebGridPagerModes` and
  `SortDirection`, plus the internal data sources and `DynamicHelper`.
  - The grid takes the request's `HttpContext` as its first constructor argument. In views, `new WebGrid(...)` becomes
    `new WebGrid(Context, ...)`. Passing the context needs no setup at startup and cannot fail because something was
    not configured. In C#, `new WebGrid` is left, with a note; the corpus has none.
  - It reads the query string and `PathBase + Path`, so links keep a virtual directory, as `Request.Path` did on
    System.Web.
  - HTML comes back as `IHtmlContent`. A column's format that returns `IHtmlContent` (`Html.ActionLink`, `Html.Raw`,
    `Html.Partial`, a Razor template) is written as it is. Anything else is HTML-encoded.
  - The renderer is rewritten as C# from the generated file, with the same text in the same order, `\r\n` included.
    Output tests pin it: a precomputed page in the footer pager, sorted headers under a path base, and an AJAX grid
    whose script is written once per request.
  - Views saw `System.Web.Helpers` through the Razor host's default imports. The shim's namespace is added to the
    `_ViewImports.cshtml` nearest each view that uses it, or to a new one in its `Views` folder.
    `@using System.Web.Helpers` in a view becomes the shim's.
  - Left alone: a project that declares a type with one of the shim's public names (an app's own `SortDirection`
    included), and other grids whose names end in `WebGrid`.

## Consequences

- Bonobo's WebGrid errors are gone, and the shim compiles there. Its repository list now shows a different error:
  `Html.Raw(...).ToHtmlString()`, which ASP.NET Core's `IHtmlContent` does not have. That has nothing to do with the grid.
- Replay compares response bodies. Where the shim's output differs from System.Web's, it shows up as a diff.
- System.Web.Helpers' other helpers (`Chart`, `WebImage`, `WebMail`, `Crypto`, `Json`) are not ported.
