# 0114: Every Web API template goes on each conventional action

Date: 2026-12-07

## Context

This is read-only-api slice 2 (ADR 0113). The app registers 3 Web API convention routes:
- `api/v1/{controller}/{action}/{id}` and `api/v2/{controller}/{action}/{id}`, in two `AreaRegistration` classes whose
  `RegisterArea` only calls `context.Routes.MapHttpRoute`;
- `api/{controller}/{id}`, in `WebApiConfig`.

All three have `id = RouteParameter.Optional`. `webapi2-controllers` (ADR 0075) took one `prefix/{controller}/{id}`
template only, so every controller got a note and no route. `global-asax-program` left `RegisterAllAreas` and the
`MapHttpRoute` in `WebApiConfig`.

Web API's controller selector matches the `{controller}` value against controller class names alone. It ignores
namespaces and MVC areas. So each controller answered on all three templates: `api/v2/sailings/next` reached the V1
`SailingsController`. The owner chose to keep every template on every action, over assigning templates by area folder
or leaving routes noted (owner answer, 2026-12-07).

## Decision

- **A shared reader, `WebApiRoutes`**, takes every `MapHttpRoute` template in the project, in path order.
  - One `prefix/{controller}/{id}` template is taken as before (ADR 0075).
  - Anything else must have the form `prefix/{controller}`, then `{action}`, then `{id}`, each part only if present.
  - It must have no defaults except `new { id = RouteParameter.Optional }`, and that default only with `{id}`.
  - It must have no constraints or handler.
  - No two templates may be able to match one URL. Web API took the first registered match, and attribute routes
    have no order.
  - Otherwise every controller keeps the note, with the reason.
- **`webapi2-controllers`** gives each conventional action one verb attribute per template, the whole template on
  each:
  - `[action]` stands for `{action}`.
  - `{id}`/`{id?}` is added, as in ADR 0075, when the action has an `id` parameter and the template has `{id}`.
  - Attributes it adds, or a bare `[HttpGet]` alone in its list, go one per line. Several in one list are
    comma-joined. `AcceptVerbs` gets a `Route =` per copy.
  - A single template without `{action}` keeps ADR 0075's class `[Route]`.
- **Where Web API could never choose:** on a template without `{action}`, two or more actions that answer a verb and
  read the same parameter names from the URL got Web API's "multiple actions" 500 for every request. They get no
  route from that template, with a note.
  - An action is skipped only if every verb it answers is tied that way, so a URL Web API answered is never dropped.
  - In read-only-api, `Next` and `NextCutoff` (both `GET`, no parameters) get no `api/sailings` route.
- **`global-asax-program`** treats a `MapHttpRoute` as handled once `WebApiRoutes` accepts the project's templates and
  no `ApiController` is left. That applies in `WebApiConfig` and as a statement of `RegisterArea`.
  - An area whose `RegisterArea` holds only such calls is translated to nothing, and its registration file is
    deleted.
  - `[Area]` is never put on a `ControllerBase` controller, the Web API controllers `webapi2-controllers` rewrote:
    Web API ignored areas.

## Consequences

- `quelvo eval --baseline` against the ADR 0113 baseline: 0 regressions and 1 better. `synthetic-read-only-api` goes
  from 9 errors to 5, with the 4 `AreaRegistration` errors gone. The corpus total goes from 187 to 183, and the baseline
  is regenerated.
- What is left in read-only-api is `WebApiConfig`'s message handler and exception filter, and `Application_Error`
  (the next slices).
- A scratch run of the migrated app (those three files set aside by hand, no database):
  - `api/health`, `api/v1/health/get`, `api/v2/HEALTH/Get`, `api/v1/sailings/next` and
    `api/v2/sailings/nextcutoff` answered 200;
  - `api/sailings` (Web API's "multiple actions" case) answered 404, and so did `api/v2/lanetariffs/detail` without
    an id, which Web API also answered 404 because no action matched;
  - the database actions reached their code and failed on the missing database (500).
- Wide tier: only read-only-api moves. In synthetic, `webapi2-controllers` goes from 9 notes to 5, alone and chained.
  `global-asax-program` goes from 32 to 31 chained only: alone, the controllers still hold Web API's base class, so it
  keeps the routes. NuGetGallery and eShopModernizing are unchanged. All pass.
- Every action now carries up to one attribute per template, three in read-only-api. That is verbose, but it is what
  Web API answered.
- As in ADR 0075, an action without an `id` parameter gets no `{id}` segment. A URL that sent one anyway
  (`api/v1/sailings/next/5`, which Web API answered) now gets 404.
