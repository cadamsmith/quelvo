# Web API 2 controllers to ASP.NET Core controllers

## Detect

- Package `Microsoft.AspNet.WebApi` (`quelvo scan` finding `QV1005`).
- Classes deriving from `ApiController`; `IHttpActionResult`, `HttpResponseMessage`, `ResponseMessage(...)`.
- `App_Start/WebApiConfig.cs` with `MapHttpAttributeRoutes` and `MapHttpRoute("api/{controller}/{id}")`.
- `autofac.webapi2`, `Unity.WebApi` or another resolver set on `GlobalConfiguration.Configuration.DependencyResolver`.

## Steps

The `webapi2-controllers` codemod does steps 1, 2 and the status-code part of 4, and adds `[FromBody]` where Web API
read the body ([ADR 0075](../docs/decisions/0075-webapi2-controllers-codemod.md)). It writes a note for what it
leaves: no usable route template, actions that return `HttpResponseMessage`, other `ResponseMessage(...)` calls, and
parameters whose binding it cannot tell.

1. Derive from `ControllerBase`. Keep the class name.
2. Put the convention route on the class as an attribute (`[Route("api/brands")]` for `BrandsController`), and give
   every action a verb attribute (`[HttpGet]`, `[HttpGet("{id}")]`, `[HttpDelete("{id}")]`). Web API 2 picked
   actions by HTTP verb and method name; ASP.NET Core does not. With several `MapHttpRoute` templates (in area
   registrations too) or an `{action}` template, every conventional action gets one verb attribute per template:
   Web API chose controllers by name alone, ignoring areas, so each answered on all of them
   ([ADR 0114](../docs/decisions/0114-every-web-api-template-on-each-action.md)).
3. Leave `[ApiController]` off unless the owner wants its behaviour: it adds automatic 400s for invalid models and
   ProblemDetails bodies that Web API 2 never sent.
4. Map the results: `Ok(x)` and `NotFound()` keep their names; `ResponseMessage(new HttpResponseMessage(code))` →
   `StatusCode((int)code)` (or `NotFound()`/`Ok()`); an `HttpResponseMessage` with `StreamContent` → write to
   `Response.Body`, set `Response.ContentLength`, and set the `Content-Type` the old app actually sent. Content the
   old code gave no type still went out as `text/html` (ASP.NET's default); check a recorded response, not the
   code.
5. Keep the wire format: `PropertyNamingPolicy = null` for PascalCase JSON (see
   [json-casing-and-dates](json-casing-and-dates.md)), and, because Web API 2 offered XML,
   `AddXmlDataContractSerializerFormatters()` plus `RespectBrowserAcceptHeader = true`.
6. Delete `WebApiConfig` and the Web API dependency resolver; the controllers resolve from the app's container.
   An exception filter (`config.Filters.Add(new X())`, `X : ExceptionFilterAttribute`) becomes MVC's
   `ExceptionFilterAttribute` with `OnException(ExceptionContext)`, `context.Result = new ObjectResult(value) {
   StatusCode = ... }` for `context.Request.CreateResponse(status, value)`, and is added in `AddControllers`. The
   codemods do this for the simple shape ([ADR 0115](../docs/decisions/0115-web-api-filters-handlers-and-output.md)).
7. Rewrite each `DelegatingHandler` in `config.MessageHandlers` as middleware: read the request before `await next()`,
   and set response headers in `Response.OnStarting` (they cannot change once the body starts). The codemod only notes
   it: until it is rewritten, it does not run.

## Gotchas

- Web API had no plain-text formatter: a `string` result went out as a JSON string (`"text"`), and `null` as a 200
  with `null`. ASP.NET Core writes a string as `text/plain` and `null` as a 204. In a Web API-only project the codemod
  removes `StringOutputFormatter` and `HttpNoContentOutputFormatter` to keep Web API's output (ADR 0115). In a project
  with MVC, decide per action: MVC's string actions wrote text.
- A `void` Web API action answered 204; on ASP.NET Core it answers 200 with no body.
- The class-level route also keeps the MVC convention route (`{controller}/{action}/{id}`) from reaching these
  actions. Without it, `/Brands/Get` becomes a URL that never existed.
- Without `RespectBrowserAcceptHeader`, a browser that asked for XML gets JSON; with it, it gets XML, as before.
- Web API 2 answered unknown `/api/...` URLs with a JSON `{"Message":"No HTTP resource was found..."}` 404; ASP.NET
  Core answers an empty 404.
- Web API read a complex-type parameter (a class) from the body with no attribute; ASP.NET Core without
  `[ApiController]` reads it from the form and query, and binds an empty object from a JSON body. Add `[FromBody]`.
- Actions returning `string` change `Content-Type` (`QV2003`); see [json-casing-and-dates](json-casing-and-dates.md).

## Verify

- Replay every API URL three times: `Accept: application/json`, `Accept: application/xml`, and a browser's `Accept`
  header. Compare status, `Content-Type` and body.
- Replay an unknown `/api/...` URL and a wrong verb (expect 405) to see the error responses.
- Check casing on the raw body: tools that parse JSON case-insensitively (PowerShell's `ConvertFrom-Json`) cannot
  see it.
