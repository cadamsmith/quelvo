# 0203: Routing types move whole, System.Web's abstractions become ASP.NET Core's, UrlHelper becomes IUrlHelper

Date: 2026-12-12

## Context

The first round against the ADR 0201 bar (measured by ADR 0202: 75 causes in 3+ of the six apps in scope). The
largest source causes there are `UrlHelper` (5 apps, 663 errors), `RouteValueDictionary` (4 apps, 937), the
`HttpContextBase` family (4 apps: `HttpContextBase` 413, `HttpRequestBase` 141), `RouteData` (5 apps, 86) and
`RouteCollection` (4 apps, 99).

`route-value-dictionary` (ADR 0162) already moved `RouteValueDictionary`, but only in a file whose only
`System.Web.Routing` type it was. Real files mix routing types: 35 files in NuGet Gallery and 118 in SmartStoreNET import
the namespace. The owner chose native ASP.NET Core types for libraries over the System.Web adapters (ADR 0201).

## Decision

- **`route-value-dictionary` moves every routing type ASP.NET Core has by the same name.** That is
  `RouteValueDictionary`, `RouteData`, `RouteBase`, `Route`, `RouteCollection`, `VirtualPathData`, `IRouteConstraint`,
  `IRouteHandler` and `RouteDirection`, all to `Microsoft.AspNetCore.Routing`.
  - A file that also names a type ASP.NET Core lacks (`RouteTable`, `RequestContext`, `HttpMethodConstraint`,
    `StopRoutingHandler`) keeps `using System.Web.Routing;`, so the error points there, and gets the new using after
    it. This reverses ADR 0162's "leave mixed files alone".
  - Only `RouteValueDictionary` and `RouteData`'s values behave the same. For the others, a differing constructor or
    `Match` signature fails to compile at the member, not at the type.
  - `aspnetcore-framework-reference` now also counts these types, so a library that uses them gets the shared
    framework.
- **A new codemod, `http-abstractions`,** runs right after `aspnetcore-framework-reference`, before
  `httpcontext-current-accessor` and `request-members`.
  - In a file that imports `System.Web`, or with the full name `System.Web.X`, it renames `HttpContextBase`,
    `HttpRequestBase` and `HttpResponseBase` to `HttpContext`, `HttpRequest` and `HttpResponse`,
    `HttpSessionStateBase` to `ISession`, and the `Wrapper` types to the same.
  - `new HttpContextWrapper(x)` becomes `x`.
  - Only the types change, so `request-members`, `response-members` and the build → fix loop see ASP.NET Core types,
    and the members that differ fail where they are.
  - `Response.Redirect(url)` keeps its name but no longer ends the request. Replay checks that.
  - `authorize-attribute-filter` now accepts `AuthorizeCore(HttpContext)` as well as `AuthorizeCore(HttpContextBase)`.
- **A new codemod, `url-helper-interface`,** runs after `mvc-api-moves`.
  - In a file importing MVC, `UrlHelper` as a type in a declaration, cast or type argument becomes `IUrlHelper`, which
    is what a controller's or view's `Url` is. That includes `this UrlHelper` in extension methods.
  - `new UrlHelper(...)`, its static members and classes deriving from it are left to fail.

## Consequences

- **Eval: 0 regressions, 1 better (Bonobo), 0 new.** The baseline is regenerated.
- **The bar falls from 6,479 shared errors to 4,204,** and from 75 causes to 78. `RouteValueDictionary`, `RouteData`,
  `RouteCollection`, `HttpContextBase` and `HttpRequestBase` leave it as source causes. `UrlHelper` goes from 663 errors
  to 53. Fixing a type reveals its members, which join the bar as new causes (`HttpRequest.Url`,
  `ControllerContext.RequestContext`), as ADR 0201 expected.
- **NuGet Gallery's Core project now gets past its types,** so its build shows the next layer: Azure Storage SDK calls,
  `HttpServerUtility`, cookies.
- What's still in the bar is largely views (`HtmlHelper`, `System.Web.UI`), `HttpContext` as a static,
  `RouteValueDictionary` through MVC 5's assemblies (CS7069, ADR 0202), and filters (`HandleErrorAttribute`).
