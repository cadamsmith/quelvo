# 0085: `views-webconfig-to-viewimports` drops an `@model HandleErrorInfo` the view never reads

Date: 2026-12-07

## Context

In the ADR 0084 baseline, the largest failure group was `CS0234` (`System.Web.Mvc`) at line 1 of
`Views/Shared/Error.cshtml`. It appeared in 6 of 10 entries: `synthetic-fat-controller`, `synthetic-static-context`
and `synthetic-fenwick-assets`, `-permits`, `-training` and `-visitors`. Each entry also had a copy of the error in the
Razor generator's `Error_cshtml.g.cs`.

The MVC 5 template's error view starts with `@model System.Web.Mvc.HandleErrorInfo`. `HandleErrorAttribute` passed that
model with the exception and the controller and action names. ASP.NET Core has no `HandleErrorInfo`. A handler added
with `UseExceptionHandler` reads the exception from `IExceptionHandlerPathFeature`. None of the six views reads `Model`,
and no other `HandleErrorInfo` view is in quelvo-corpus (NuGetGallery and eShopModernizing have none).

## Decision

- **`views-webconfig-to-viewimports` gets a third pass rather than a new codemod.**
  - Notes come only from project codemods (`ProjectChanges.Notes`). The other two view codemods are file codemods:
    `html-partial-async` works on views and `mvc-api-moves` on `.cs` files.
  - This codemod already rewrites `.cshtml` files outside `App_Code` and leaves notes on them.
  - A view now makes the codemod apply on its own, with no `Views/Web.config` needed.
- **An `@model HandleErrorInfo` line is deleted when nothing else in the view reads `Model`.**
  - Both spellings match: fully qualified (optionally `global::`) and bare `HandleErrorInfo`. The template's
    `Views/Web.config` imports `System.Web.Mvc`, so the bare form is common.
  - Only the line and its line ending go. A byte order mark before it stays, and so does a blank line after it.
  - The session pass then runs on the result, so a view gets both changes.
- **"Reads `Model`" means `Model` as a word anywhere else in the view, case-sensitive**, so `@model` itself does not
  count. A false match only keeps the line and leaves a note, which is the safe side.
  - A view that reads it (`Model.Exception`, `ControllerName`, `ActionName`) keeps the line with a note. The note
    points to `Context.Features.Get<IExceptionHandlerPathFeature>()` (`Error`, `Path` and `RouteValues`).
- **`UseExceptionHandler` is not wired here.** Dropping `@model` does not change whether the view is reachable.
  `global-asax-program` already notes the dropped `HandleErrorAttribute`. A view with no model is the right shape for a
  later `/Error` action that returns `View("Error")`.
- **Left alone:** `@model` of another type (including another namespace's `HandleErrorInfo`), and a view-level
  `@using System.Web.Mvc`, which is a separate error that nothing in the corpus has.

## Consequences

- `quelvo eval --baseline` against the ADR 0084 baseline: 0 regressions, 6 better, 0 new errors. Each of the six
  entries loses exactly the two `Error.cshtml` errors, and no error hidden behind them appeared:
  - `synthetic-fat-controller` goes from 7 errors to 5.
  - `synthetic-static-context` goes from 41 to 39.
  - `synthetic-fenwick-assets` goes from 8 to 6.
  - `synthetic-fenwick-permits` goes from 7 to 5.
  - `synthetic-fenwick-training` goes from 11 to 9.
  - `synthetic-fenwick-visitors` goes from 6 to 4.
  - Across all ten entries the total goes from 254 to 242.
- The baseline is regenerated. The largest failure groups are now in 4 entries each: `System.Web.Optimization`,
  `AreaRegistration`/`AreaRegistrationContext`, `HttpApplication` and `BundleCollection`.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes with the same counts as `main`. The counts are per
  project, and the six projects were already counted as applicable and changed through their `Views/Web.config`.
  No note is added, because no view reads `Model`.
- The codemod's name now covers less than it does. Its summary and the `docs/architecture.md` row say what it does.
- The error view still renders only once someone adds an exception handler that routes to it.
