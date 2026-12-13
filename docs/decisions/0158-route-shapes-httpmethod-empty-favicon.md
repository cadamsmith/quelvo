# 0158: global-asax-program translates HTTP method constraints, String.Empty defaults and the favicon IgnoreRoute

Date: 2026-12-10

## Context

Bonobo Git Server (ADR 0150) still has `HttpApplication` after the codemods. `global-asax-program` skips its
Global.asax because it has an OWIN `Startup`: the Startup resolves an `IAuthenticationProvider` that config picks
(cookie, Windows or WS-Federation), and each one configures OWIN auth. With that skip turned off in a scratch run, the
codemod still left most of the file. One of the reasons was that `RegisterRoutes` was left whole, because three shapes
in Bonobo's `RouteConfig` were not ones it translates:

- `new { method = new HttpMethodConstraint("GET") }` on the four git protocol routes;
- `String.Empty` as a default (`action = String.Empty`, `id = String.Empty`) on three routes;
- `routes.IgnoreRoute("{*favicon}", new { favicon = @"(.*/)?favicon.ico(/.*)?" })`, a widely copied snippet.

The owner chose to handle these route shapes first: they are deterministic, and any MVC app can have them. Unity DI,
the bundles, and the OWIN auth come in later slices.

## Decision

- **`HttpMethodConstraint(...)`** with string literal methods becomes
  `new HttpMethodRouteConstraint(...)` in the route's `constraints`, and `Program.cs` gets
  `using Microsoft.AspNetCore.Routing.Constraints;`. This was checked at run time on .NET 10.0.16, in a scratch app with
  two `MapControllerRoute` routes. The GET-only route answered GET with 200 and POST with 404; the POST-only route did
  the reverse. MVC 5 also gave 404 when no route matched the method.
- **`String.Empty`** (`string.Empty`, `System.String.Empty`) as a route default is read as `""`, which the codemod
  already treats as an optional parameter (the MVC 1 template's idiom). Only route defaults read it this way.
- **The favicon `IgnoreRoute`** is dropped, as the template's `{resource}.axd/{*pathInfo}` already is. The shape is
  exact: one catch-all parameter whose only constraint is a regex naming `favicon.ico`. ASP.NET Core has no
  `IgnoreRoute`; the static files middleware serves `/favicon.ico` from `wwwroot`, and a request it can't serve
  matches no controller action and gets 404, as the ignored route did. Other `IgnoreRoute` calls are still left.
- **The OWIN skip stays.** Bonobo's Global.asax is still left with a note until its auth is ported.

## Consequences

- With the OWIN skip turned off in a scratch run, all 20 of Bonobo's routes translate and `RouteConfig.cs` is deleted.
  With it on, as shipped, nothing changes for Bonobo yet.
- **Eval against the ADR 0157 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new,** and the results are identical,
  so the baseline is unchanged. No other entry has these shapes in a RouteConfig the codemod reaches.
- Bonobo's Global.asax still needs, in later slices: the Unity container with config-driven registrations and a filter
  provider, the bundles (a file missing from the project, an `Include` that is not a string literal), the per-request
  culture handler that reads `Session`, an `Application_Error` that runs a controller, and the OWIN auth.
