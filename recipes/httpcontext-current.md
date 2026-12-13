# Replace HttpContext.Current

## Detect

- `HttpContext.Current` (or `System.Web.HttpContext.Current`) anywhere, especially in class libraries and static helpers.
- `quelvo scan` finding `QV2001` gives the count and first location per project.
- `System.Web` referenced from non-web projects.

## Steps

1. In controllers, views and middleware, use the `HttpContext` already available there.
2. In services, inject `IHttpContextAccessor` (register with `AddHttpContextAccessor()`), or better, pass in only the values needed (user id, tenant, culture).
3. Replace static helpers that read `HttpContext.Current` with injected services. A class library needs
   `<FrameworkReference Include="Microsoft.AspNetCore.App" />` for `HttpContext`, `IHttpContextAccessor` or
   `IHtmlContent`. The `aspnetcore-framework-reference` codemod adds it to a library that referenced `System.Web` and
   names its pipeline types ([ADR 0095](../docs/decisions/0095-aspnetcore-framework-reference-for-system-web-libraries.md)).
   In such a library, the `httpcontext-current-accessor` codemod turns `HttpContext.Current` into
   `CurrentHttpContext.Value`, a static holder for the app's `IHttpContextAccessor`, so the library's static API keeps
   its shape ([ADR 0096](../docs/decisions/0096-httpcontext-current-static-accessor-in-libraries.md)). Each app that
   uses the library calls `AddHttpContextAccessor()` and `CurrentHttpContext.Configure(...)` in `Program.cs`.
   A web project's static code (a static `RequestHeaders` or `CurrentUser` class) gets the same holder, or shares the
   one a library it references has; `global-asax-program` writes the two setup lines into the `Program.cs` it
   generates, for the web project's holder and its libraries' ([ADR 0113](../docs/decisions/0113-static-httpcontext-current-in-web-projects.md)).
   Reads through `using Ctx = System.Web.HttpContext;` count too, when the alias is only ever used as `Ctx.Current`.
   The alias goes, and a read the codemod leaves (`Ctx.Current.Server...`) is spelled `HttpContext.Current` again for
   the codemods that read that shape ([ADR 0118](../docs/decisions/0118-httpcontext-alias-and-header-members.md)).
   Reads only a Debug build compiles (in `#if DEBUG`) are rewritten too, and `HttpContext.Current.IsDebuggingEnabled`
   becomes Web.config's `<compilation debug>` per environment, from its transforms
   ([ADR 0126](../docs/decisions/0126-debug-only-httpcontext-and-static-mappath-through-the-request.md)).
   In a web project, a class made per request where an `HttpContext` is in reach (a log4net property object created
   in `Application_BeginRequest`, say) can keep the request it was made for: the `httpcontext-current-captured`
   codemod gives it a constructor and passes the middleware's `context`
   ([ADR 0110](../docs/decisions/0110-captured-httpcontext-for-per-request-objects.md)).
4. Replace `HttpContext.Current.Session/Application/Cache` with ASP.NET Core session, a singleton service, and `IMemoryCache`/`IDistributedCache`.
   For the cache, the `httpruntime-cache-to-memorycache` codemod moves `HttpRuntime.Cache` and
   `HttpContext.Current.Cache` to `System.Runtime.Caching.MemoryCache.Default`, a process-wide cache static code can
   still reach ([ADR 0094](../docs/decisions/0094-httpruntime-cache-to-memorycache.md)). Move to an injected
   `IMemoryCache` later if the code becomes a service. The rest of the System.Web cache API is in
   [system-web-cache](system-web-cache.md).

## Gotchas

- A test that installed a fake with `HttpContext.Current = ...` no longer reaches library code that reads
  `CurrentHttpContext.Value`: configure the holder with an accessor holding the fake instead.
- `IHttpContextAccessor.HttpContext` is `null` outside a request (background work, startup) where old code sometimes got away with it.
- The context does not flow the same way across threads; code that captured it for `Task.Run` breaks.
- `CallContext.LogicalGetData/LogicalSetData` (the logical call context, gone with Remoting) becomes a generated
  `LogicalCallData` over `AsyncLocal`, which flows the same way: into async continuations and child tasks, not back
  (`logical-call-data`, ADR 0182). `CallContext.GetData/SetData` (the thread's data) is left.
- Logging helpers that read `HttpContext.Current` lazily in `ToString()` (log4net context properties) should hold the
  request they were created for instead.
- Session, Application and Cache semantics differ: session needs explicit setup and serialization, and values are not live object references.
- MVC 5 locked the session per request, so one user's requests ran one at a time unless a controller had
  `[SessionState(Disabled or ReadOnly)]`. ASP.NET Core's session never locks: every request runs in parallel, and
  two requests writing the same key race. `session-state-attribute` drops the attribute (ADR 0180).
- The System.Web cache trimmed itself under memory pressure, with limits set in `<caching><cache>` in `web.config`.
  `MemoryCache.Default` trims too, but its limits come from `CacheMemoryLimitMegabytes` and
  `PhysicalMemoryLimitPercentage`, and `web.config` settings do not carry over. A cache dependency (`CacheDependency`,
  `SqlCacheDependency`) has no `MemoryCache.Set` overload: use a `CacheItemPolicy` with `ChangeMonitors`
  (`HostFileChangeMonitor`), or `IMemoryCache` with change tokens.
- `Session["X"]` returns `object`; `Context.Session.GetString("X")` returns `string`. The
  `views-webconfig-to-viewimports` codemod rewrites only the reads a view prints (ADR 0044). A read that is cast,
  compared or stored in a `var` needs the `ISession` method matching how the value is now written (`GetString`,
  `GetInt32`, or `Get` plus deserialization), and the writer must change with it. In controllers and views, the
  `session-typed-access` codemod does this per key when every store of the key is a known int or string
  ([ADR 0108](../docs/decisions/0108-session-typed-access.md)). A key whose stores it cannot type is typed by its
  reads' `as T`: `as string` or `as int?` picks the matching method, and any other `T` is stored as System.Text.Json
  text (`SetString(k, JsonSerializer.Serialize(v))`, read back with `JsonSerializer.Deserialize<T>(GetString(k) ?? "null")`).
  It also covers static code reaching the session through `CurrentHttpContext.Value.Session`, or a local set to it,
  and keys held in `const string` fields ([ADR 0122](../docs/decisions/0122-session-types-from-reads.md)). Keys left
  with a note (no typed read, or reads that disagree) are yours: store them as JSON with `SetString`. Either way, save
  again after changing a value, since the session no longer holds a live reference.
- `Request` API differences: `Request.Url`, `Request.Params`, `Request.ServerVariables`, `Request.Form` access patterns all change.
  In a library, the `aspnetcore-request-members` codemod moves the ones with an exact match (`Url`, `RawUrl`,
  `ApplicationPath`, `QueryString[...]`, `UserHostAddress`, header values used as text, `HeadersWritten`;
  [ADR 0097](../docs/decisions/0097-request-members-in-libraries.md)). `UserAgent` and `ServerVariables["HTTP_..."]`
  become `(string)Headers["User-Agent"]` and `(string)Headers["X-..."]`, null when missing as before
  ([ADR 0118](../docs/decisions/0118-httpcontext-alias-and-header-members.md)). Other server variables (`REMOTE_ADDR`,
  `SERVER_NAME`) have no single counterpart and are left.
- `Response` differs too. The `aspnetcore-response-members` codemod, with the same receivers as the request one,
  moves `OutputStream` to `Body` and `AppendHeader`/`AddHeader` to `Headers.Append`, and `Write`/`BinaryWrite` to
  awaited `WriteAsync` where the function is already `async` and the argument is plainly a string
  ([ADR 0170](../docs/decisions/0170-response-members.md)). Other writes get a note. A synchronous write to `Body`
  through a writer compiles and throws at run time unless `AllowSynchronousIO` is set. `Redirect` keeps its name;
  `End` and `Cache` have no direct equivalent.
- An uploaded file is `IFormFile`, not `HttpPostedFileBase`. The `posted-file-form-file` codemod renames the type and
  moves `ContentLength` (`(int)Length`), a single `InputStream` read (`OpenReadStream()`, a new stream each call) and
  `SaveAs` (`CopyTo`) ([ADR 0181](../docs/decisions/0181-httppostedfilebase-to-iformfile.md)). `Request.Files` is left:
  `Request.Form.Files` may leave out an input submitted empty, which MVC 5 listed with a length of 0, so a
  `ContentLength > 0` check needs a null check too. (From ASP.NET Core's form reader; not yet seen in a real app.)
- In views, the page's own `Request` is gone: it is `Context.Request`. The `view-request-members` codemod moves
  `QueryString[...]`, `RawUrl`, `IsAuthenticated`, `Path` and cookie values there
  ([ADR 0106](../docs/decisions/0106-view-request-members.md)), and `Form[...]`, `Request[...]`, `HttpMethod`, `Url`
  and the app's own extension methods on the request. `Request.Path` included the application's own path;
  ASP.NET Core splits it into `PathBase` and `Path`.
- `Request.Form` throws on a request that isn't form-encoded, where System.Web's was empty: a view that reads a form
  field on every request, even a GET, needs `HasFormContentType` first. `Request[...]` also looked in cookies and server
  variables; the codemod reads only the query and the form.
- `ApplicationPath` was `"/"` at the site root; `PathBase` is empty there. Code that appends to it loses the slash.
- `Headers["X"]` and `Query["x"]` return `StringValues`, not `string`: cast with `(string)` where the value is used as
  text. Like `NameValueCollection`, that gives null when missing and joins repeated values with commas.
- `UserHostAddress` becomes `Connection.RemoteIpAddress`, which Kestrel can give in IPv4-mapped IPv6 form
  (`::ffff:10.0.0.1`).
- `throw new HttpException(403, ...)` set the response status in System.Web. ASP.NET Core has no such type, and an
  unhandled exception is a 500. In a library, the `httpexception-shim` codemod gives the project its own
  `HttpException` so the code compiles ([ADR 0099](../docs/decisions/0099-httpexception-shim-in-libraries.md)). The app
  must map it to its status: `ExceptionHandlerOptions.StatusCodeSelector`, or return a result instead of throwing.

## Verify

- Replay requests that depend on user, session and request data and compare responses for the same recorded session.
- Add integration tests (`WebApplicationFactory`) for flows that use session state across several requests.
