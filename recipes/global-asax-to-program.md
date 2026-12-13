# Global.asax to Program.cs

## Detect

- `Global.asax` / `Global.asax.cs` with `Application_Start`, `Application_BeginRequest`, `Application_Error`, `Session_Start`, etc.
- `App_Start/` classes: `RouteConfig`, `FilterConfig`, `BundleConfig`, `WebApiConfig`.

## Steps

The `global-asax-program` codemod writes `Program.cs` from `RouteConfig`, `FilterConfig`, `WebApiConfig` and
`BundleConfig` when it can translate every line of them, deletes them, and keeps the JSON casing the app sent
([ADR 0076](../docs/decisions/0076-global-asax-to-program-codemod.md); bundles:
[ADR 0077](../docs/decisions/0077-bundles-to-dragonbundles.md)). It keeps an Autofac container built in a
`Global.asax.cs` method, and moves the startup code that resolved from it after `Build()`
([ADR 0079](../docs/decisions/0079-autofac-container-in-program.md)). It leaves the rest of `Global.asax.cs` with a
note: steps 1 to 5 below for other containers, request events, errors and session. Areas whose `RegisterArea` only
calls `context.MapRoute` become `MapAreaControllerRoute` with `[Area]` on their controllers
([ADR 0086](../docs/decisions/0086-areas-to-map-area-controller-route.md)); other areas are left with a note. Session from an
in-process `<sessionState>`, and `Application_BeginRequest` and `Session_Start` as middleware on a static class, are
done too when every handler translates ([ADR 0080](../docs/decisions/0080-request-events-and-session-as-middleware.md)).

1. Move `Application_Start` setup into `Program.cs`: services into the DI container, routes into endpoint mapping, global filters into MVC options.
   The app's own parameterless static setup calls (`AutomapperConfig.Configure();`) and `ServicePointManager` settings
   move as written, in order, after `Build()`
   ([ADR 0178](../docs/decisions/0178-application-start-setup-calls-route-clear-image-ignoreroutes.md)); one that sets
   MVC's own registries (`DependencyResolver`, `ViewEngines`) is left to translate. Whatever else `Application_Start`
   still does stays in it, made `internal static`, and `Program.cs` calls it once after `Build()`, with those setup
   calls left in place among it; private helpers it calls become static
   ([ADR 0231](../docs/decisions/0231-application-start-lift-state-events-error-page.md)). Check each step it still
   does on ASP.NET Core.
   Filter classes keep their base types: `ActionFilterAttribute` and the action, result and exception filter contexts
   are in `Microsoft.AspNetCore.Mvc.Filters`, a using `mvc-api-moves` adds
   ([ADR 0117](../docs/decisions/0117-mvc-filter-types-using.md)). What their contexts lost (`ActionDescriptor.ActionName`,
   `HttpContextBase`) still needs a hand port. Hand-written filters on `FilterAttribute` become `Attribute`s with the same interfaces, `AuthorizationContext`
   becomes `AuthorizationFilterContext`, and a set `Order` becomes `IOrderedFilter` (default -1, as before;
   `filter-attribute-filter`, [ADR 0182](../docs/decisions/0182-filter-attributes-compile-wildcards-logical-call-data.md)).
   `AuthorizeAttribute` subclasses become authorization filters
   (`authorize-attribute-filter`, [ADR 0125](../docs/decisions/0125-authorize-attribute-subclasses-as-authorization-filters.md)).
   A controller's `OnResultExecuting`/`OnResultExecuted` overrides have no base method on ASP.NET Core: implement
   `IResultFilter` on the controller, which ASP.NET Core runs around its own results (checked on .NET 10, ADR 0183).
2. Turn per-request events (`Application_BeginRequest`, `Application_EndRequest`, `Application_AuthenticateRequest`) into middleware.
   The codemod does `Application_AcquireRequestState` (after `UseSession`; a `Session == null` test is
   `HasSession(context)`) and `Application_EndRequest` (outermost, in a `finally`) as well (ADR 0231).
3. Replace `Application_Error` with `UseExceptionHandler` (and status code pages if the app had custom errors).
   An `Application_Error` that only logs (reading `Server.GetLastError()`, `Request.RawUrl`/`Url`,
   `HttpContext.Current`) is made a middleware by the codemod: first in `Program.cs`, it catches, runs the body with
   the caught exception, and rethrows, so the response is what it was
   ([ADR 0116](../docs/decisions/0116-application-error-as-rethrowing-middleware.md)). One that clears the error and
   renders an error action with `new XController().Execute(new RequestContext(..., routeData))` runs that action again
   through the pipeline, with a 404 no endpoint answered raised as `HttpException(404)` as MVC 5 did (ADR 0231). Any
   other that calls `Server.ClearError()` or writes the response stays for a hand port.
4. Replace `Session_Start`/`Session_End` logic; there is no direct equivalent. Session values that are objects go
   through a generated in-process `SessionObjects` store ([ADR 0232](../docs/decisions/0232-session-objects-in-process-store.md)).
5. Delete `Global.asax` once every event handler has a new home.

## Gotchas

- **Error pages.** A global `HandleErrorAttribute` with custom errors on (usually the release transform's `On`) rendered
  `Views/Shared/Error` with a 500 and handled the exception, so ELMAH and other error reporting never saw it.
  `global-asax-program` keeps that with `MvcHandleError` and `CustomErrors:Mode`, plus the developer page where custom
  errors were off ([ADR 0192](../docs/decisions/0192-custom-errors-error-reports-pdfsharp.md)).
- **A missing required parameter.** MVC 5 refused to run an action when a non-nullable simple parameter (`int id`)
  had no value in the request, so the request failed and got reported. ASP.NET Core passes 0 and runs it, so a bad
  request quietly succeeds. `global-asax-program` adds `MvcRequiredParameters`, which fails it as MVC 5 did
  ([ADR 0191](../docs/decisions/0191-fat-controller-replay-findings.md)). The fat-controller replay caught this: legacy
  500, plus an error report and mail; migrated 200 "not found".
- ELMAH's `<errorMail>` becomes ElmahCoreEx's `ErrorMailNotifier`, configured from `Elmah:ErrorMail:*` and `Smtp:*`
  (ADR 0191).
- `Session_End` has no equivalent at all; logic there must be redesigned.
- `Application_Error` plus `customErrors` produced specific status codes and pages; reproduce them or the error responses change.
- `Application_Error` saw a 404 as an `HttpException`; ASP.NET Core answers 404 without an exception, so the
  middleware no longer sees them. In a Web API app it now also sees controller exceptions, which Web API turned into
  500s before `Application_Error` ran.
- `RouteConfig` shapes the codemod translates ([ADR 0158](../docs/decisions/0158-route-shapes-httpmethod-empty-favicon.md)):
  `new HttpMethodConstraint("GET")` becomes `new HttpMethodRouteConstraint("GET")` (both answer 404 to another verb),
  a `string.Empty` default is an optional parameter, and the favicon `IgnoreRoute` is dropped because static files
  serve `/favicon.ico` and a miss is still 404. So is one constrained to an image file type, and a first
  `routes.Clear()` when there are no areas (ADR 0178). ASP.NET Core has no `IgnoreRoute`: other ones are left with a note.
- Startup order was implicit in `Application_Start`; in `Program.cs` the service registration and pipeline order are two separate lists.
- `Application` state (a global dictionary) becomes a singleton service.
- MVC 5 also matched an area's controllers through a route outside the area (namespace fallback), usually ending in a
  missing view. ASP.NET Core never sends a non-area route to an `[Area]` controller, so those URLs answer 404.
- An area that maps Web API routes (`context.Routes.MapHttpRoute`) is not an MVC area on ASP.NET Core: give its
  controllers attribute routes with the area's prefix (see the webapi2-to-controllers recipe).
- `Application_BeginRequest` ran for every request, static files included: its middleware goes before
  `UseStaticFiles`.
- `Session_Start` ran only for handlers with session state (MVC, not Web API or static files; in Web Forms, pages).
  Run its replacement only for those endpoints, after `UseSession`, or API responses and static files start setting
  a session cookie. A session holds text, not objects: store what a view printed, and parse it where code read it
  back as another type.
- ASP.NET Core has no `IsNewSession`: a loaded session with no keys is a new one.
- `User` in `Session_Start` was the request's principal: authentication had run by then. It becomes `context.User`
  ([ADR 0090](../docs/decisions/0090-session-start-user-as-context-user.md)), which is the signed-in user only when
  `UseAuthentication` runs before the middleware. `User` in `Application_BeginRequest` was still null (it ran before
  authentication), while `context.User` never is, so the codemod leaves that one.
- `HandleErrorAttribute` with `customErrors` → `UseExceptionHandler("/Error")`. Legacy had no `/Error` URL, so the
  error endpoint should answer 404 to a direct request.
- `Views/Shared/Error.cshtml` was typed `@model HandleErrorInfo`, which ASP.NET Core does not have. The
  `views-webconfig-to-viewimports` codemod deletes that line when the view never reads `Model`
  ([ADR 0085](../docs/decisions/0085-error-view-handleerrorinfo-model.md)). Otherwise it leaves a note: read the exception
  from `IExceptionHandlerPathFeature` instead.
- No `<customErrors>` element at all means `RemoteOnly`: local requests got the detailed error page (titled with the
  exception's message), remote ones a generic page, both 500s. Tests and recordings made on the server may read
  that title. ASP.NET Core in Production writes an empty 500 body without an exception handler.
- `<globalization culture="...">` fixed the culture whatever the browser sent: `UseRequestLocalization` with that
  culture only and `RequestCultureProviders` cleared. Number parsing and validation messages depend on it.
- Do not copy the template's `UseHttpsRedirection`/`UseHsts` unless the legacy site had them.
- ELMAH becomes ElmahCoreEx at the same `/elmah.axd`, local-only and limited to the roles `elmah.axd`'s authorization
  allowed, as before ([ADR 0186](../docs/decisions/0186-elmah-to-elmahcoreex-and-net40-backports.md)). Error mail and
  error filters are not carried over: the notes say which. `ErrorSignal...Raise(ex)` in a controller becomes
  `HttpContext.RaiseError(ex)`.
- `[OutputCache]` both cached on the server and sent browser headers. `output-cache-response-cache` writes
  `[ResponseCache]` with the headers MVC 5 sent for its `Location` (`public, max-age`, `private`, `no-cache`), not the
  server copy ([ADR 0184](../docs/decisions/0184-outputcache-to-responsecache.md)). If the server copy mattered for load,
  add ASP.NET Core's `[OutputCache]` and `AddOutputCache`/`UseOutputCache`: it skips signed-in requests by default.
- System.Web sent `Cache-Control: private` with every response the app set no caching on (MVC, Web API and error
  pages alike); ASP.NET Core sends none, so a proxy may store a signed-in page. `global-asax-program` adds a middleware
  that fills it in after static files and bundles (ADR 0132). A Web API action that returned a hand-built
  `HttpResponseMessage` with buffered content sent `no-cache` (and `Pragma`, `Expires: -1`) instead; set that on the
  action by hand.

## Verify

- Replay error paths (404, 500, unauthorized) and compare status codes and bodies.
- Compare route coverage: every recorded URL must resolve to the same action in the migrated app.
