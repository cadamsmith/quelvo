# 0112: The service locator in a controller is the request's services

Date: 2026-12-07

## Context

This is fenwick-training slice 2 (ADR 0111). Its last 2 errors were
`DependencyResolver.Current.GetService<ITrainingService>()` in two `SessionsController` actions. MVC 5's
`DependencyResolver` is gone on ASP.NET Core. The corpus has 23 `DependencyResolver.Current` uses outside tests:
- 2 in fenwick-training;
- 21 in NuGetGallery. Of those, one is in a controller (`AppController.GetService<T>()`); the rest are in startup code,
  helpers, views and middleware.

In a controller, `HttpContext.RequestServices` is the exact counterpart:
- it is the request's scope, which is what Autofac's MVC 5 resolver used (`AutofacDependencyResolver` resolves from the
  request lifetime scope), and what the Autofac integration gives ASP.NET Core (ADR 0079);
- `GetService` returns null for an unregistered service, as MVC 5's did.

## Decision

- **`mvc-api-moves`** rewrites `DependencyResolver.Current` (bare or `System.Web.Mvc.`-qualified) to
  `HttpContext.RequestServices` when it is the receiver of `GetService` or `GetServices`, generic or not, inside an
  instance member of a controller class.
- **The generic forms and `GetServices`** are extension methods, so the file gets
  `using Microsoft.Extensions.DependencyInjection;`. `GetService(Type)` is `IServiceProvider`'s own.
- **Left:** static members and classes that are not controllers, where no request is in reach. They fail to compile,
  and the DI recipe says to inject.

## Consequences

- `quelvo eval --baseline` against the ADR 0111 baseline: 0 regressions and 1 better. **`synthetic-fenwick-training`
  builds** (2 errors → 0), so all four template-family apps build. The corpus total goes from 189 to 187, and the
  baseline is regenerated.
- In NuGetGallery, `AppController`'s `GetService<T>()` is rewritten and gets the using; `NuGetContext`, which is not a
  controller, is left. The wide tier's counts are unchanged for all three trees, since those files were already
  changed by `mvc-api-moves`. All three pass.
