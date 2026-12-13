# 0171: Library and static `HostingEnvironment.MapPath` and `HttpRuntime` paths go through an environment holder

Date: 2026-12-10

## Context

`server-mappath` (ADRs 0046, 0091, 0126) gives instance code an injected `IWebHostEnvironment`. It leaves
`HostingEnvironment.MapPath` in static code that no instance reaches, because that call worked outside a request and
the request's services would not (ADR 0126). BlogEngine.Core has 28 `HostingEnvironment.MapPath` calls, mostly paths
known only at run time in static code. It also has 6 `HttpRuntime` app paths: `AppDomainAppPath`, `BinDirectory` and
`AppDomainAppVirtualPath`.

The owner chose in rounds of questions (Status comment on #3, 2026-12-10, and this PR's round):
- a static `IWebHostEnvironment` holder, like `CurrentConfiguration` (ADR 0165);
- library and static `MapPath` through ADR 0091's run-time mapping;
- `HttpRuntime` paths only where the mapping is exact. `AppDomainAppVirtualPath` is left with a note: in ASP.NET Core
  the path base belongs to each request (`HttpRequest.PathBase`), not to the app.

## Decision

- **A new project codemod, `hosting-environment-static-accessor`,** runs right after `server-mappath`, so it sees
  only what that step left. In a library (not `Microsoft.NET.Sdk.Web`), it rewrites anywhere. In a web project it
  rewrites only static code (a static member, or any member of a static class): there, instance code is
  `server-mappath`'s.
  - `HostingEnvironment.MapPath(x)`, simple or qualified → `CurrentWebHostEnvironment.MapPath(x)`.
  - `HttpRuntime.AppDomainAppPath` as `Path.Combine`'s first argument → `CurrentWebHostEnvironment.Value.ContentRootPath`.
    It is only rewritten there, because the old value ends in a separator and `ContentRootPath` doesn't.
    `Path.Combine` doesn't mind the difference; `+` and other uses would, so they are left.
- **Anywhere:** `HttpRuntime.BinDirectory` → `AppContext.BaseDirectory`. Both are the folder the app's assemblies load
  from, ending in a separator. This needs no holder.
- **Left, with a note:** `HttpRuntime.AppDomainAppVirtualPath`.
- **The holder:** the project gets `CurrentWebHostEnvironment.cs` in its root namespace.
  - `Value` throws until `Configure(IWebHostEnvironment)` is called.
  - `MapPath` is ADR 0091's `MapVirtualPath` logic, in one place per project instead of one helper per class:
    - `~` and `~/` map to the content root, and `App_Data` stays under it;
    - a first folder that exists only under the web root maps there;
    - anything else maps to the content root;
    - a path not starting with `~/` throws.
  - It also turns `\` into `/` first, since BlogEngine builds paths with `Path.Combine`. A missing web root counts as
    "not there" instead of throwing.
- **Setup,** as in ADR 0165:
  - A `Program.cs` that `global-asax-program` wrote gets `global::Root.CurrentWebHostEnvironment.Configure(app.Environment);`
    after `builder.Build()`.
  - Other projects get a note with that line.
  - A library without the shared framework also gets `server-mappath`'s note that it needs
    `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- A project that already has a `CurrentWebHostEnvironment` is left, with a note.

## Consequences

- In BlogEngine.Core (a migration of the corpus copy):
  - 20 `MapPath` calls go through the holder, and 1 `AppDomainAppPath` becomes `ContentRootPath`. `server-mappath`
    injects the rest.
  - 1 `BinDirectory` becomes `AppContext.BaseDirectory`.
  - The 2 `AppDomainAppVirtualPath` reads in the XML membership and role providers are left with notes.
  - BlogEngine.NET (the web project) gets its own holder for its static code. Both projects get the setup note,
    because BlogEngine.NET's Web Forms startup has no generated `Program.cs` yet.
- A static field initialized through the holder reads it when its type is first used. Before `Configure`, that throws
  `TypeInitializationException`: loud, and it points at the setup line. BlogEngine's `BlogGeneratorConfig` is like this.
- `MapPath` used to accept request-relative and `/`-rooted paths. Those now throw instead of guessing a root. That is
  the same trade as ADR 0091.
- **Eval against the ADR 0170 baseline (SDK 10.0.405): 0 regressions, 3 better, 0 new.** The baseline is regenerated.
  Every error that goes away is a `System.Web.Hosting` CS0234:
  - `blogengine-net`: 289 → 277 distinct errors (12 files);
  - `bonobo-git-server`: 68 → 66 (static code in `Global.asax.cs` and `PathEncoder.cs`);
  - `smartstore-net`: 169 → 168.
