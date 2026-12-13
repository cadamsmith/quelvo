# 0115: Web API exception filters, message handlers and output formatters

Date: 2026-12-07

## Context

This is read-only-api slice 3 (ADR 0114). After slice 2, `global-asax-program` left `WebApiConfig.Register` for two
lines:
- `config.MessageHandlers.Add(new HeaderLoggingHandler())`: a `DelegatingHandler` that times each call, traces the
  `X-Harborline-*` headers, and adds an `X-Harborline-Elapsed-Ms` response header.
- `config.Filters.Add(new ApiExceptionFilterAttribute())`: a Web API `ExceptionFilterAttribute`. For a `SqlException`
  or `EntityException` it sets `context.Response = context.Request.CreateResponse(HttpStatusCode.ServiceUnavailable,
  "The rates database is not available.")`.

The filter's file did not compile either. Both are the only cases of their kind in the corpus. The owner chose to note
the handler and translate the rest of `WebApiConfig` (owner answer, 2026-12-07).

Wire format matters too. Web API had no plain-text formatter. With the XML formatter removed, as here, a string
result went out as a JSON string, and `null` as a 200 with `null`. ASP.NET Core's `StringOutputFormatter` writes a
string as unquoted `text/plain`, and `HttpNoContentOutputFormatter` turns `null` into a 204. V1's `NextCutoff` returns
a bare string, and the filter's reason is a string.

## Decision

- **`webapi2-controllers` converts a Web API exception filter of one shape:**
  - a file whose only class derives from `System.Web.Http.Filters.ExceptionFilterAttribute`;
  - which overrides only `OnException(HttpActionExecutedContext c)`, with a block body;
  - which reads of `c` only `c.Exception` and `c.ActionContext.ActionDescriptor.ActionName`, and assigns
    `c.Response = c.Request.CreateResponse(status[, value])` as a statement.

  It becomes MVC's `ExceptionFilterAttribute`:
  - `OnException(ExceptionContext c)`;
  - `c.ActionDescriptor.RouteValues["action"]` for the action name;
  - `c.Result = new ObjectResult(value) { StatusCode = (int)status }`, or `new StatusCodeResult(...)` without a value.

  Anything else leaves the file with a note that names what it reads.
- **`global-asax-program`**, in a Web API configuration method:
  - adds `config.Filters.Add(new X())` to `AddControllers` when `X` is now MVC's exception filter (a Web API filter
    still leaves the method);
  - takes the filter file's usings, as it does for MVC filters;
  - accepts `config.MessageHandlers.Add(new H())` with a note: the handler no longer runs, and should be rewritten as
    middleware that sets response headers in `Response.OnStarting`.
- **In a Web API-only project** (Web API configured, no views, no MVC controllers), `AddControllers` removes
  `StringOutputFormatter` and `HttpNoContentOutputFormatter`. A project with MVC is left alone, because MVC's string
  actions wrote text.

## Consequences

- `quelvo eval --baseline` against the ADR 0114 baseline: 0 regressions and 1 better. `synthetic-read-only-api` goes
  from 5 errors to 1: the `WebApiConfig` and filter errors are gone. The one left is `HttpApplication` in
  `Global.asax.cs`, which `Application_Error` keeps (the next slice). The corpus total goes from 183 to 179, and the
  baseline is regenerated.
- A scratch run of the migrated app, with `Global.asax.cs` set aside by hand and a probe controller added:
  - `api/v1/sailings/nextcutoff` answered 200 `application/json; charset=utf-8` with `""`;
  - an action throwing `EntityException` answered 503 `application/json` with `"The rates database is not
    available."`, with no unhandled-exception log;
  - an action returning `null` answered 200 with `null`;
  - a missing connection string (an `InvalidOperationException`) passed the filter and answered 500.
- Wide tier: counts are unchanged for all three trees, and all pass. In read-only-api, the handler note replaces the
  "Register is left" note. eShopModernizing's `WebApiConfig` is in an MVC project, so it gets no formatter change.
- `HeaderLoggingHandler` compiles but does not run, so `X-Harborline-Elapsed-Ms` is missing until someone rewrites it.
  A replay against recorded responses will show the missing header.
- Not handled: a `void` Web API action answered 204, and ASP.NET Core answers 200. Web API's default 500 body
  (`{"Message":"An error has occurred."}`) is now empty.
