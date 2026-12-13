# 0110: A per-request object keeps the request it was made for

Date: 2026-12-07

## Context

This is eShop MVC slice 2 (ADR 0109). After slice 1, `eshop-modernizing-mvc` had one error. `Global.asax.cs` declares
`WebRequestInfo`, a log4net property object whose `ToString()` reads
`HttpContext.Current?.Request?.RawUrl + ", " + HttpContext.Current?.Request?.UserAgent` when a log line is written.
`Application_BeginRequest` creates one per request. `global-asax-program` turns that handler into a middleware method
with an `HttpContext context` parameter (ADR 0080).

ADR 0096's `CurrentHttpContext` accessor covers libraries only. A web project can inject, and extending the accessor
would mean rewiring `Program.cs` and running before `global-asax-program`, whose `Session_Start` matching expects
`HttpContext.Current`. The finished migration in the corpus (`eShopMigratedMVC`) does something narrower: it gives
`WebRequestInfo` a constructor taking the request, and passes `context`.

## Decision

- **A new project codemod, `httpcontext-current-captured`,** runs right after `global-asax-program`. A class qualifies
  when:
  - it is plain: not static, partial, abstract or generic, no base type, no subclass in the project, no constructor,
    and no member named `context`;
  - it reads `HttpContext.Current` only in instance methods and properties;
  - every `new C()` in the project has no arguments and sits in a method with an ASP.NET Core `HttpContext` parameter.
- **It gets** `private readonly HttpContext context;` and a constructor that sets it. Each creation passes that
  parameter.
- **Its reads become the field.** It rewrites only these chains; anything else refuses the class:
  - `HttpContext.Current` in a null check → `context`;
  - `Request.RawUrl` → `context.Request.GetEncodedPathAndQuery()` (ADR 0097's choice);
  - `Request.Url` → `new Uri(context.Request.GetEncodedUrl())`;
  - `Request.UserAgent` → `(string)context.Request.Headers.UserAgent`, null when missing as before.
  - `aspnetcore-request-members` cannot do these: it runs earlier and does not follow `?.`.
- **`?.` on the context and on its `Request` goes.** The context is the middleware's non-null parameter, and ASP.NET
  Core's `Request` is never null.
- **Notes.** A class nothing creates with `new` (a static helper, a service the container makes) is not this shape.
  It is left silently, because it fails to compile and says so. Other refusals are near misses and get a note.
- **Meaning.** The object now reads the request it was made for, not "the current one". Within the request that is
  the same. A log written after the request ends, on a flow that inherited the logical context, now reads a finished
  context; before, it read none.

## Consequences

- `quelvo eval --baseline` against the ADR 0109 baseline: 0 regressions and 1 better. **`eshop-modernizing-mvc`
  builds** (1 error → 0). The corpus total goes from 195 to 194, and the baseline is regenerated.
- A scratch .NET 10 app ran the generated class from a `BeginRequest` middleware:
  - it rendered `/probe?berth=4&n=a%20b, Harbor/1.0`;
  - with no user agent, it rendered `/probe, `, the same text as the old null.
- The codemod's own eShop output (with `new WebRequestInfo(context)`) was read and built by hand with 0 errors.
- Wide tier: all three pass.
  - eShopModernizing: chained, eShop MVC changes. The Web Forms solution's `WebRequestInfo` gets a note, because its
    `Global.asax` is not middleware.
  - NuGetGallery: 6 notes chained (7 alone), for classes it creates with `new` that have a base type or a
    constructor.
  - synthetic: no notes.
  - A first version noted every class that read `HttpContext.Current`, which gave 26 notes, mostly static helpers. That
    is why classes nothing creates are now silent.
