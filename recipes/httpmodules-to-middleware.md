# HttpModules and HttpHandlers to middleware

## Detect

- Classes implementing `IHttpModule` or `IHttpHandler`; `.ashx` files.
- `<httpModules>`/`<httpHandlers>` in `system.web`, or `<modules>`/`<handlers>` in `system.webServer` of `web.config`.

## Steps

1. List every module and handler with the pipeline events it subscribes to (`BeginRequest`, `AuthenticateRequest`, `EndRequest`, ...).
2. Rewrite each module as middleware; map each event to the right position in the pipeline in `Program.cs`. In a class
   library, the `ihttpmodule-to-middleware` codemod rewrites a module whose `Init` only subscribes its own methods
   ([ADR 0100](../docs/decisions/0100-ihttpmodule-to-middleware-in-libraries.md)): the class keeps its name, so each app
   registers it with `app.UseMiddleware<TheModule>()`. `global-asax-program` writes that for each module Web.config
   registers from a package or a referenced project, and the middleware sets up its own library's holders
   (`middleware-holder-setup`, [ADR 0190](../docs/decisions/0190-web-config-modules-registered-as-middleware.md)). Authentication-stage modules go after `UseAuthentication` and
   before `UseAuthorization`. A module with a static constructor converts too; one with instance constructors is left
   with a note ([ADR 0172](../docs/decisions/0172-caching-shim-hosting-members-static-module-constructors.md)).
3. Rewrite each handler as an endpoint (`app.Map...`), a controller action, or terminal middleware; keep the same URL.
   See [http-handlers-to-endpoints](http-handlers-to-endpoints.md).
4. Remove the `web.config` registrations.

## Gotchas

- Order matters: IIS event order was implicit, middleware order is the order of registration.
- Modules ran for every request, including static files, depending on `runAllManagedModulesForAllRequests`; middleware placed after `UseStaticFiles` does not.
- Response headers must be set before the response starts; `EndRequest`-style header changes need `Response.OnStarting`.
  Code in `EndRequest` that needs the finished response (timings, the final status after an error page) belongs in
  `Response.OnCompleted` instead.
- `CompleteRequest()` did not stop the handler that called it; it made the pipeline skip to `EndRequest`. Middleware
  ends a request by not calling `next`.
- `Response.Redirect(url, true)` meant "end the response" in System.Web; in ASP.NET Core the `bool` is `permanent`,
  so the same call compiles and sends a 301 instead of a 302.
- IIS-level modules (URL Rewrite, compression, Windows auth) are not in the app at all and need their own replacement.
- Telemetry modules (`ApplicationInsightsHttpModule`, `TelemetryCorrelationHttpModule`) are replaced by a package
  (`Microsoft.ApplicationInsights.AspNetCore`), not rewritten. Without a key or connection string both old and new
  send nothing.

## Verify

- Replay compares status, headers and bodies; module effects usually show up as header or redirect differences.
- Include requests for static files and error paths in the recording, since modules often touch them.
