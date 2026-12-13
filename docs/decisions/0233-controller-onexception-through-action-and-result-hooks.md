# 0233: A controller's OnException runs from its action and result hooks

Date: 2026-12-13

## Context

An MVC 5 controller could override `OnException(ExceptionContext)`. MVC 5 called it for an exception thrown by one of
the controller's actions, its action filters, or its result while it executed. The method sets `ExceptionHandled` and
a `Result` to answer in place of the error. Four controllers in the corpus do this:
- Bonobo's `GitController` logs the error and answers 500 with its text. Its real work runs inside a result, the
  git command's output.
- NuGet Gallery's `ApiController` maps errors to status codes.
- Chiro and SmartStore do it in their base controllers, which log. SmartStore's also calls `base.OnException`.

ASP.NET Core has no `OnException` on `Controller`, and never calls a controller's own exception handler. A probe app on
.NET 10 confirmed this: a controller that implements `IExceptionFilter` is never called. Exception filters also skip
errors thrown while a result executes: such an error is a 500.

ASP.NET Core does call two of the controller's own hooks:
- its `OnActionExecuted(ActionExecutedContext)`, with the action's exception unhandled in the context;
- `OnResultExecutionAsync`, through the result filter it adds for a controller that implements `IAsyncResultFilter`.
  It runs around the result, with the result's exception in the executed context.

The alternatives were these:
- an exception filter only, which misses Bonobo's errors;
- a filter attribute that also wraps results;
- leaving a note.

The owner chose to cover actions and results.

## Decision

`controller-on-exception` keeps the method in the controller. It changes the class whose `OnException` overrides
MVC's own (its base is `Controller`, through project classes that declare none):
- `override` becomes `virtual`, so the project's subclasses keep overriding it. In a sealed class the modifier is dropped.
- `base.OnException(c);`, MVC's empty method, goes.
- The class implements `IAsyncResultFilter` and gets two members after the method:
  - `OnActionExecuted` hands an unhandled exception to `OnException` in a new `ExceptionContext`. When the exception
    is marked handled, its result replaces the action's.
  - `OnResultExecutionAsync` does the same for the result's exception. When it is handled, the handler's result runs
    in place of the failed one, if the response has not started.

Anywhere in the project, `protected override` on `OnActionExecuting(ActionExecutingContext)` or
`OnActionExecuted(ActionExecutedContext)` becomes `public override`. MVC 5 declared those hooks protected, ASP.NET Core's
`Controller` declares them public, and an override cannot change that (CS0507). NuGet Gallery's `AppController` is like
this; the `OnActionExecuted` generated in its subclass `ApiController` then overrides it and calls it.

The body of `OnException` is the app's own; other codemods move what it uses (`Response.Clear()`,
`StatusDescription`). A class that already declares `OnActionExecuted` or `OnResultExecutionAsync` is left with a note.
`HandleErrorAttribute` subclasses are filters, not controllers, and are not touched.

## Consequences

- The probe app ran the generated members on .NET 10:
  - an error in an action, or in a result before it writes, reaches `OnException`, and its result is the response;
  - an error after the result has sent bytes still reaches `OnException`, so a handler that logs still logs. The
    response cannot be replaced: the exception goes on, and ASP.NET Core ends the response. MVC 5 with buffering off
    could not replace it either.
- `OnException` now runs before the app's exception filters, where MVC 5 ran the controller's handler after the
  others. A handler that marks the error handled means the filters see none. That only matters to an app with both.
- A subclass that overrides `OnActionExecuted` without calling `base` turns the action half off. No corpus app does.
- `quelvo eval --baseline`, with the rest of the PR: 0 regressions, Bonobo and BlogEngine better. Bonobo's
  `GitController` compiles, and its last visible error is the `System.Web.Configuration` using in `Global.asax`, kept for the connection string's
  `ProviderName` (#62). NuGet Gallery's
  `AppController` CS0507 errors go, and SmartStore's and Orchard's.
