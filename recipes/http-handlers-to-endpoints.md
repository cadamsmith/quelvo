# IHttpHandler to an endpoint

## Detect

- Classes implementing `IHttpHandler` with `void ProcessRequest(HttpContext)`; `.ashx` files.
- `<httpHandlers>` in `system.web` or `<handlers>` in `system.webServer` of `web.config` naming those classes.
- `IRequiresSessionState` / `IReadOnlySessionState` on a handler.

## Steps

1. Run the `http-handler-endpoint` codemod (after `global-asax-program`,
   [ADR 0164](../docs/decisions/0164-ihttphandler-to-endpoint-class.md)). For each plain handler it drops
   `IHttpHandler`, the session marker interfaces and `IsReusable`, and turns `ProcessRequest` into
   `public async Task ProcessRequestAsync(HttpContext context)` with the body unchanged.
2. Each `web.config` entry with an exact path and any verb becomes
   `app.Map("/path", context => new T().ProcessRequestAsync(context));` before `app.Run();` in the `Program.cs` that
   `global-asax-program` wrote. Otherwise the line is in a note: a wildcard path (`*.js.axd`, choose a route pattern),
   a verb list (use `app.MapMethods`), or a project without that `Program.cs` (Web Forms startup).
3. Run `aspnetcore-response-members` after it ([ADR 0170](../docs/decisions/0170-response-members.md)): in the now
   `async` method, `Response.Write(string)` becomes `await Response.WriteAsync(...)` and `BinaryWrite(b)` becomes
   `await Response.Body.WriteAsync(b)`. `OutputStream` becomes `Body` and `AppendHeader`/`AddHeader` become
   `Headers.Append` everywhere. Request members are `aspnetcore-request-members`' (see
   [httpcontext-current](httpcontext-current.md)).
4. Port by hand what is left: abstract handlers, explicit, virtual or override `ProcessRequest`, `IHttpAsyncHandler`,
   `Response.End` and `Response.Cache`, and `Write` calls with an `object` or `char` argument or outside an `async`
   function (each has a note naming the line).
5. Handlers that needed session need `app.UseSession()` before the mapping.

## Gotchas

- Until its writes are awaited, `ProcessRequestAsync` warns CS1998 (no `await`). With warnings as errors that is a build
  error: finish step 3 or 4, don't silence it.
- `OutputStream` → `Body` compiles, but a synchronous write to it (an `XmlWriter` or `StreamWriter` over the stream)
  throws `InvalidOperationException` at run time unless the app sets `AllowSynchronousIO`. Each `Body` passed on to a
  writer gets a note: buffer into a `MemoryStream` and copy it with `CopyToAsync`, or use the writer's async API.
- System.Web's `Write` took `object` and `char` too; `WriteAsync` takes only a string. `Write(x)` with a non-string
  needs `x.ToString()` (check the culture of numbers and dates).
- A handler registered in IIS but not in the app's `web.config` (machine-level, or in `applicationHost.config`) has no
  entry to map. Compare the legacy route list with the endpoints. (From IIS's configuration rules; not yet seen in a
  real app.)
- The mapping creates a new handler per request, whatever `IsReusable` said.

## Verify

- Replay each mapped path, including verbs the handler rejects: status, `Content-Type` and body must match.
- Replay large or binary responses (images, downloads) to catch synchronous writes that throw at run time.
