# 0231: What Application_Start still does is a static method; AcquireRequestState, EndRequest and an error page are middleware

Date: 2026-12-13

## Context

`global-asax-program` moves routes, bundles, filters, areas and the app's own parameterless setup calls (ADR 0178) out
of `Application_Start`. It makes the global class a static class with request events as middleware (ADR 0080,
ADR 0116) only when nothing else is left. Anything else left kept the class an `HttpApplication`, which .NET 10 does
not have, so the file did not compile and none of its startup code ran.

Bonobo Git Server is the eval entry the owner chose to take end to end. Its global class still had:
- logging setup and an update run in `Application_Start`, around the calls ADR 0178 moves;
- an `Application_AcquireRequestState` that picks the request's culture from session or `Accept-Language`;
- an `Application_Error` that renders `HomeController`'s error actions itself.

Elsewhere in the corpus, Orchard and Opserver have `Application_EndRequest`.

The owner chose the general pieces plus Bonobo's two (owner answer, 2026-12-13):
- the leftover startup code runs from `Program.cs`;
- `AcquireRequestState` and `EndRequest` become middleware;
- session objects get a store (ADR 0232);
- an `Application_Error` that renders an error controller runs that action again.

## Decision

- **Leftover `Application_Start` code stays in `Application_Start`, which becomes
  `internal static void Application_Start()`.** `Program.cs` calls it once after `Build()`, in place of ADR 0178's
  separate calls.
  - The statements that moved before `Build()` (routes, bundles, areas, filters) are removed from it.
  - ADR 0178's calls and the Unity setup call (ADR 0229) stay inline, in their original order. The method then takes
    `IUnityContainer unityContainer`.
  - Private instance helpers it calls become static, when they use no instance or `HttpApplication` member either.
  - A note lists what it still does and asks to check each step on ASP.NET Core.
  - The class is left as before, with a note, when what is left uses any of these:
    - `this`, an `HttpApplication` member, or another instance member;
    - `HttpContext.Current` (there is no request at startup), `sender` or `e`;
    - an early `return`;
    - a local declared by a statement that moved;
    - one of MVC's registries (`GlobalFilters`, `RouteTable`, ...), which needs translating, not moving.
- **`AntiForgeryConfig.UniqueClaimTypeIdentifier = ClaimTypes.NameIdentifier` is dropped**, at the top level or nested,
  with a note.
  - ASP.NET Core's antiforgery already uses the `sub` claim, then `NameIdentifier`, then `Upn`. Checked in
    `src/Shared/SecurityHelper/SecurityHelper.cs` of dotnet/aspnetcore.
  - Other values are left.
- **`Application_AcquireRequestState` is middleware after `UseSession`** (and after `Session_Start`'s).
  - It loads the session for MVC controller actions, then calls the handler's body, now
    `private static void OnAcquireRequestState(HttpContext context)`. The body keeps its early returns.
  - In the body:
    - `HttpContext.Current` and `Context` become `context`;
    - `Request`, `Response`, `Session` and `User` become the context's;
    - `UserLanguages` is the `Accept-Language` header split as System.Web split it.
  - A test of the session against `null` becomes `HasSession(context)`. ASP.NET Core's session exists for every request
    once `UseSession` ran. System.Web gave one only to handlers that asked for it, and MVC controllers did. The helper
    applies Session_Start's controller test (ADR 0080).
- **`Application_EndRequest` is the outermost middleware.** It calls `OnEndRequest(context)` in a `finally` after the
  rest of the request, because it ran for failed requests too. A body that touches the response is left: the response
  may have started.
- **An `Application_Error` that shows an error page itself is middleware that ends the error.** The shape it
  recognizes:
  - `IController c = new XController(); c.Execute(new RequestContext(..., routeData));`
  - with `Server.ClearError()` in the handler.
  - Only Bonobo has it.
- **What that middleware does:**
  - Its body runs as before. `Response.Clear()` clears `context.Response`, which in both stacks also resets the status
    to 200.
  - `Server.ClearError()`, `Response.TrySkipIisCustomErrors` and the controller go.
  - The call becomes `ReExecute(context, next, routeData)`. That clears the endpoint and route values, sets the path to
    `/{controller}/{action}`, and runs the rest of the pipeline again, as `UseExceptionHandler` does.
  - When the body tests for `HttpException`, a 404 that no endpoint answered and nothing started becomes
    `HttpException(404)`, which is what MVC 5 raised for a URL no controller took.
  - `httpexception-shim` (ADR 0099) now also gives web projects the type.
- **`System.Web.Helpers` joins the namespaces whose dead usings are dropped**, now that its only use was the
  `AntiForgeryConfig` line.
- **Two related fixes:**
  - `server-mappath` writes `CurrentWebHostEnvironment.Value` (ADR 0171) for `HttpContext.Current.Server.MapPath` in
    static code. Before, it wrote the request's services (ADR 0126), and a call from `Application_Start`, which now runs,
    threw. `hosting-environment-static-accessor` writes the holder for such files.
  - `aspnetcore-request-members` translates `UserLanguages` everywhere (ADR 0227).

## Consequences

- A probe app on .NET 10 ran the error middleware as written, with Bonobo's handler shape:
  - an action that throws got the error action, 200;
  - a thrown `HttpException(404)`, an unknown controller and a path with too many segments got `PageNotFound`, 200;
  - an action's own `NotFound()` stayed an untouched 404. MVC 5's `HttpNotFoundResult` never reached
    `Application_Error` either.
  - A missing static file now gets `PageNotFound`, where IIS's static file handler answered with its own 404.
- `quelvo eval --baseline`: 0 regressions, Bonobo better.
  - **Bonobo:** 8 → 6 visible and 53 → 35 hidden errors. Its global class is a static class now. What is left in it
    is the connection string's `ProviderName` (#62).
  - **Others:** BlogEngine, Orchard, Umbraco and YAFNET each 1 hidden error fewer (`UserLanguages`, dead usings).
  - **NuGet Gallery:** 2,062 → 2,061. Its web project uses `NuGetGallery.Core`'s `HttpException`, not a second one:
    the shim leaves a web project whose referenced project names the type.
  - The same run counts each project once across solutions (#59), so SmartStore reads 11,932, the same on a second run.
  - Totals: 1,262 → 1,260 visible, 43,189 → 43,156 hidden. The baseline is regenerated.
