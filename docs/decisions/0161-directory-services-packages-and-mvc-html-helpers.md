# 0161: DirectoryServices packages, and MVC 5 HTML helper extensions moved to IHtmlHelper and HtmlString

Date: 2026-12-10

## Context

After ADR 0160 the largest missing-type groups were in Bonobo Git Server and SmartStoreNET. Grouped by type:

- **Bonobo:** about 40 of its CS0246/CS0234 errors are its Active Directory backend (`Helpers/ADHelper.cs` and
  `Data/AD*.cs`): `System.DirectoryServices`, `PrincipalContext`, `UserPrincipal`, `GroupPrincipal`, `Domain`. The
  rest of `Helpers/` is one file each: a bundle transform, `HostingEnvironment` in `PathEncoder`, and
  `CustomHtmlHelpers`, whose extensions take `HtmlHelper` and return `MvcHtmlString`/`IHtmlString`. 16 C# files in
  4 corpus apps use `MvcHtmlString`.
- **SmartStoreNET:** its largest group is 55 errors in `Tools/SmartStore.WebApi.Client`, a Windows Forms desktop
  client (`WinExe`). After that come the `HttpContextBase`/`HttpRequestBase` family in `SmartStore.Core` (50
  errors: 26 in `Fakes/`, its own fake HTTP context classes, and 13 in `Extensions/HttpExtensions.cs`),
  `System.Web.Hosting`, `System.Web.Routing` and `System.Web.Caching`.

## Decision

- **`namespace-packages` (ADR 0159) lists `System.DirectoryServices` and
  `System.DirectoryServices.AccountManagement`,** each as its own package at 10.0.15. A file that imports
  `AccountManagement` gets both, which is what that package depends on anyway. The packages compile everywhere and
  run on Windows only, as the code did on .NET Framework.
- **A new codemod, `mvc-html-helpers`,** runs before `mvc-api-moves` on C# files that import `System.Web.Mvc`
  (and rewrites `System.Web.Mvc.MvcHtmlString` written out in any C# file):
  - an extension's receiver `this HtmlHelper` (or `HtmlHelper<T>`) becomes `IHtmlHelper`. Views call helpers on
    `IHtmlHelper`, so an extension on ASP.NET Core's concrete `HtmlHelper` would compile and never be found;
  - `MvcHtmlString.Create(x)` becomes `new HtmlString(x)`, `MvcHtmlString.Empty` becomes `HtmlString.Empty`, and the
    type `MvcHtmlString` becomes `HtmlString`;
  - `IHtmlString` becomes `IHtmlContent`, as ADR 0098 does in libraries.
  The file gets the `Microsoft.AspNetCore.Html` and `Microsoft.AspNetCore.Mvc.Rendering` usings it needs. Razor
  writes `HtmlString` and `IHtmlContent` without encoding, as MVC 5 did `MvcHtmlString`, so the views render the
  same. `ToHtmlString()` and other uses of `HtmlHelper` are left to fail to compile.
- **Not in this batch:**
  - **The Windows Forms client** is outside the current scope (MVC 5 and Web Forms, CLAUDE.md). Its project would
    need `net10.0-windows` and `UseWindowsForms`.
  - **The `HttpContextBase` family** is the next large piece. Half of SmartStore.Core's errors are its fake HTTP
    context classes, which subclass `HttpContextBase` and its siblings. ASP.NET Core has `DefaultHttpContext` instead,
    so they need design, not a rename.

## Consequences

- **Eval against the ADR 0160 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  `bonobo-git-server` goes from 113 distinct errors to 68, with no new ones. Its largest group now is CS0616 ×39, the
  authorize attributes ADR 0125 leaves for a person. `smartstore-net` doesn't move. 10 of its 11 `MvcHtmlString`
  files are in `SmartStore.Web`, `SmartStore.Web.Framework` and `SmartStore.Services`, which the build doesn't reach
  yet. The eleventh, `SmartStore.Core`'s `LocalizedString`, writes `System.Web.Mvc.MvcHtmlString.Create(...)` without
  the using. The codemod rewrites that qualified form too, with or without the using. The class's one reported error
  is another, though: it implements `IHtmlContent` without `WriteTo`.
