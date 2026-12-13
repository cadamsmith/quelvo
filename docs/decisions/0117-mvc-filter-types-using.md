# 0117: MVC filter types get the Filters using

Date: 2026-12-07

## Context

The owner chose `synthetic-static-context` as the next entry to make build (owner answer, 2026-12-07). It shows 24
eval errors. An unmasked build of the migrated app, done by hand, showed at least 27 more behind them. For that
build, the custom `AuthorizeAttribute` subclasses, `Global.asax.cs` and `JsonNetResult` were stubbed out, so their
own errors are not in that count yet. The work is split into slices, cheapest unmasking first.

The first slice concerns `Filters/LogActionAttribute.cs`, which derives from `ActionFilterAttribute` and overrides
`OnActionExecuted(ActionExecutedContext)`. ASP.NET Core has both types, with those members. They are in
`Microsoft.AspNetCore.Mvc.Filters`, not in `Microsoft.AspNetCore.Mvc`, which is what `mvc-api-moves` swaps
`System.Web.Mvc` for. The class did not compile, and each use of `[LogAction]` was a CS0616. `mvc-api-moves`' own
fixture had the same gap: an `ActionFilterAttribute` without the using.

## Decision

- When `mvc-api-moves` replaces `using System.Web.Mvc;`, it also adds `using Microsoft.AspNetCore.Mvc.Filters;` if
  the file names one of these types:
  - `ActionFilterAttribute`;
  - `IActionFilter`, `IResultFilter`, `IExceptionFilter`;
  - `ActionExecutingContext`, `ActionExecutedContext`, `ResultExecutingContext`, `ResultExecutedContext`,
    `ExceptionContext`.

  A member access of the same name, such as `x.ExceptionContext`, does not count. These are the types whose ASP.NET
  Core namesakes are in that namespace.
- Members that differ (`ActionDescriptor.ActionName`, `HttpContextBase`) and MVC 5's `AuthorizeAttribute`
  (`AuthorizeCore`, `HandleUnauthorizedRequest`) are not translated here. They fail to compile, as before.

## Consequences

- `quelvo eval --baseline` against the ADR 0116 baseline: 0 regressions and 1 better. static-context goes from 24
  errors to 21: the `LogActionAttribute` errors and its CS0616 are gone. The corpus total goes from 178 to 175, and the
  baseline is regenerated.
- NuGetGallery: 15 files gain the using and nothing else (filters, controllers that override filter methods, and
  tests). This was checked against a migration from before the change. The wide tier's counts are unchanged in all
  three trees, and all pass.
