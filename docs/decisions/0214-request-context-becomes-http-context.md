# 0214: RequestContext becomes HttpContext

## Context

After ADR 0213, `RequestContext` is the largest MVC cause in the common-shapes bar (ADR 0201): 178 errors in five
apps, nearly all CS0246 in type positions. Behind it are its member causes: `.RequestContext` read from
`HttpRequest`, `ViewContext`, `ControllerContext`, the filter contexts and `IUrlHelper` (about 120 errors more in
Orchard alone).

MVC 5's `RequestContext` is a pair: the request's `HttpContextBase` and its `RouteData`. ASP.NET Core has no such
type. Its `HttpContext` carries the route data (`GetRouteData()`), and its `ActionContext`, which `ControllerContext`,
`ViewContext` and the filter contexts derive from, has both `HttpContext` and `RouteData`.

The hops are read from objects that already exist in ASP.NET Core (`Request`,
`filterContext`, `ViewContext`, `ControllerContext`, URL helpers). The constructions are few, mostly
fakes in tests: Orchard 25, Umbraco 7, SmartStore 6, Bonobo 1.

The owner chose this cause next (2026-12-12), leaving Web Forms in the bar as written.

## Decision

A codemod, `request-context-http-context`, makes `HttpContext` stand in for `RequestContext`, following ADR 0201's
native types for libraries:

- **The type.** In a file that imports `System.Web.Routing`, `RequestContext` in a type position becomes
  `HttpContext`. `System.Web.Routing.RequestContext` written out becomes `Microsoft.AspNetCore.Http.HttpContext`.
- **Its members, on a name declared with it.** For a parameter, local, field or property, `rc.HttpContext` becomes
  `rc` and `rc.RouteData` becomes `rc.GetRouteData()`. The name is resolved through the scopes around it, so another
  method's `context` is not touched.
- **The hop.**
  - `x.RequestContext` becomes `x.HttpContext`.
  - `x.RequestContext.HttpContext` becomes `x.HttpContext`.
  - `x.RequestContext.RouteData` becomes `x.RouteData`.
  - On a request (`Request`, `_httpRequest`), the route data is `x.HttpContext.GetRouteData()`.
  - On a URL helper (`Url`, `urlHelper`), the hop goes through `x.ActionContext`.
  - The receiver is told apart by its name, as MVC code names them. A receiver named otherwise (`handler`, `this`) is
    left alone.
- **Left to fail to compile:**
  - `new RequestContext(...)`. Its route data can differ from the request's, as in Orchard's
    `new RequestContext(httpContext, new RouteData())`. An `HttpContext` in its place would compile, and URL generation
    would then silently pick up the current request's route values. The same goes for `new UrlHelper(requestContext)`.
  - A class deriving from `RequestContext`, and `typeof(RequestContext)`.
  - A method whose retyped parameter would collide with an overload that already takes `HttpContext` (or
    `HttpContextBase`, which `http-abstractions` has already made `HttpContext`). Two such overloads would be a
    duplicate member, or one would call itself.
- **A file that also imports Web API** (`System.Web.Http*`) is left whole: there `actionContext.RequestContext` is Web
  API's `HttpRequestContext`, another type.
- It runs before `route-value-dictionary`, so a file that no longer names `RequestContext` has its
  `System.Web.Routing` using moved like any other.

**Accepted replay differences:** none expected from this codemod.
- `ActionContext.RouteData` and `HttpContext.GetRouteData()` are the request's route data, as
  `RequestContext.RouteData` was outside a child action.
- Inside a child action, MVC 5's was the child's. Child actions become view components
  (`child-action-view-component`), which see the parent request's route data and get their values as arguments.
  Any difference there belongs to that conversion.
- A retyped method's caller that built its own `RequestContext` fails to compile, instead of losing its route data.

## Consequences

- **Eval (2026-12-12):** 0 regressions; SmartStoreNET better; baseline regenerated.
  - `RequestContext` as a type: 176 errors → 59.
  - `.RequestContext` hops (CS1061): 225 → 65. `ControllerContext.RequestContext` and `IUrlHelper.RequestContext`
    leave the bar.
  - Bar: 208 causes and 8,368 errors → 211 and 8,231.
  - Three of the newly revealed causes are members MVC 5 had and ASP.NET Core lacks, or that now compile far enough to
    show: `RouteData.GetRequiredString` (35) and `HttpRequest.RequestType` (5). `KeyValuePair` (10) also joined the bar,
    but not for that reason; ADR 0215 corrects it.
  - The fourth, `HttpContext.RouteData` (4, in three apps), comes from this codemod. It works one file at a time, so
    when it retypes a member declared as `RequestContext`, readers of `.RouteData` in other files are not adjusted.
    They fail to compile at that line.
- **ADR 0213's account of `HtmlHelper`'s last 43 errors was wrong,** and is corrected there. They are not files the
  codemod misses. They are `new HtmlHelper(...)` (Orchard and Umbraco, mostly tests) and BlogEngine's Web Pages
  `HtmlHelper`.
- **`UrlHelper`'s remaining errors are of the same kind:**
  - `new UrlHelper(...)`: Orchard 40, SmartStore 17, Umbraco 7.
  - 18 CS1929 errors in Umbraco, whose tree URL extensions are on Web API's `UrlHelper`.
- **User types with a `RequestContext` property** (mostly in Orchard and in fakes) get the
  property retyped. Reading it through a receiver whose name ends in `context` becomes `.HttpContext` and fails to
  compile at that line.

## Date

2026-12-12
