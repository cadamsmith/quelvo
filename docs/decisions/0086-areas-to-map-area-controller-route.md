# 0086: `global-asax-program` maps MVC areas with `MapAreaControllerRoute` and marks their controllers `[Area]`

Date: 2026-12-07

## Context

After ADR 0085, the largest failure group in the eval baseline was `AreaRegistration` and `AreaRegistrationContext`
(`CS0246`). It appeared in 4 of 10 entries:

- `synthetic-fenwick-assets` (Admin)
- `synthetic-fenwick-permits` (Admin and Reports)
- `synthetic-fenwick-training` (Admin)
- `synthetic-read-only-api` (V1 and V2)

`global-asax-program` left `AreaRegistration.RegisterAllAreas()` in `Application_Start` with a note whenever the project
had areas, and that kept `Global.asax.cs` alive too.

The three Fenwick registrations are the MVC 5 template: `AreaName` returns a literal, and `RegisterArea` makes one
`context.MapRoute` call. `read-only-api` is a different shape: its areas map Web API routes
(`context.Routes.MapHttpRoute("api/v1/{controller}/{action}/{id}")`). NuGetGallery's Admin area does more than map a
route (Dynamic Data, an ignore route, `DependencyResolver`), and its `AreaName` returns a constant.

MVC 5 gave each area route the namespaces `<registration namespace>.*`, without fallback. ASP.NET Core matches an area
route to the controllers that carry `[Area("X")]`.

## Decision

- **Extend `global-asax-program`.** The area routes belong in the `Program.cs` it writes, in order with the other routes.
- **All or nothing per project.** `RegisterAllAreas()` is translated only when every `AreaRegistration` meets all of these:
  - `AreaName` returns a string literal (`=> "X"`, `get => "X";`, or `get { return "X"; }`).
  - The class holds nothing besides `AreaName` and `RegisterArea`.
  - It is in a namespace.
  - `RegisterArea` has a block body and only calls `context.MapRoute`, with arguments the root-route translation can
    carry.
  - No area controller has MVC 5's `[RouteArea]`.

  Otherwise the call stays, and its note now names each registration and line that stopped it. A Web API route gets a
  pointer to the webapi2-to-controllers recipe.
- **Each route becomes `app.MapAreaControllerRoute(name, areaName, pattern, ...)`.** The route goes where
  `RegisterAllAreas()` was in `Application_Start`, so before the routes registered after it, as in MVC 5. Registrations
  are taken in path order: MVC 5's reflection order was not defined. Defaults and constraints fold through the same code
  as root routes. The pattern is kept as written: neither MVC 5 nor `MapAreaControllerRoute` adds the area prefix.
- **An area route with `namespaces` is refused.** At the root, `namespaces` is dropped when no two controllers share a
  name (ADR 0076). In an area it chose which controllers belong to the area, which `[Area]` would have to say instead.
- **`[Area("X")]` goes on each non-abstract `*Controller` class in the registration's namespace or one below it** (the
  namespace, not the folder). It is inserted before the class's first attribute, with its indentation and line endings.
  A class that already has `[Area]` is skipped, and so is a second part of a partial class.
- **A registration file is deleted** when the class is all it holds. Otherwise it is kept with a note, as for
  `App_Start` classes.

## Consequences

- `quelvo eval --baseline` against the ADR 0085 baseline: 0 regressions, 3 better, 0 new errors. Across all ten entries
  the total goes from 242 errors to 234.
  - `synthetic-fenwick-assets` goes from 6 errors to 4.
  - `synthetic-fenwick-training` goes from 9 to 7.
  - `synthetic-fenwick-permits` goes from 5 to 1. The one left is `HttpApplication` in `Global.asax.cs`.
    `Session_Start` reads `User`, an `HttpApplication` member, so the request events cannot become middleware (ADR 0080).
- `synthetic-read-only-api` is unchanged: its areas map Web API routes, which this decision leaves alone.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. The only change from `main` is in synthetic's
  `global-asax-program` notes:
  - Each codemod alone: 37 to 34, the three "RegisterAllAreas() is left" notes.
  - Chained: 31 to 29. Permits trades its areas note for one about `Session_Start` reading `User`, which it reaches now
    that nothing else holds the request events back.
- Behaviour change: MVC 5 also matched an area's controllers through a non-area route (namespace fallback), usually
  ending in a missing view. ASP.NET Core sends no non-area route to an `[Area]` controller, so those URLs answer 404.
  The recipe has it as a Gotcha.
