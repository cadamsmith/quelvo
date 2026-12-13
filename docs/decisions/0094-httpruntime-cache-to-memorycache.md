# 0094: The System.Web application cache becomes `MemoryCache.Default`

Date: 2026-12-07

## Context

The second slice of porting the net48 `Tidewater.Platform` package (ADR 0093). Two of `synthetic-platform-module`'s
7 errors are `using System.Web.Caching;`, in `PlatformLayout` and `RolesClient`. Both are static classes that cache
service responses in `HttpRuntime.Cache` with an absolute expiry. The same shape appears in two other entries:
- `synthetic-webforms`: `LookupData`, through `HttpRuntime.Cache`.
- `synthetic-static-context`: `CacheHelper`, through a local `var cache = HttpContext.Current.Cache`.

NuGetGallery uses a controller's `HttpContext.Cache.Add(...)` with priorities and an injected `HttpContextBase`.

ASP.NET Core's cache is `IMemoryCache`, but it reaches code only through injection, and these call sites are static.
`System.Runtime.Caching.MemoryCache.Default` runs on .NET 10 and matches the old cache on everything this rule relies
on:
- There is one instance per process, reachable from static code.
- Keys are case-sensitive strings.
- The indexer reads, and when assigned, stores with no expiry.
- `Get` and `Remove` mean the same.
- It trims itself under memory pressure.

## Decision

- **A new project codemod, `httpruntime-cache-to-memorycache`,** runs after `javascriptserializer-to-newtonsoft` on
  SDK-style projects. The receiver is `HttpRuntime.Cache` or `HttpContext.Current.Cache`, bare or with
  `System.Web.`. It becomes `MemoryCache.Default`.
  - The indexer, `Get(key)` and `Remove(key)` stay as they are.
  - `Insert(key, value)` and `Insert(key, value, null)` become
    `Set(key, value, ObjectCache.InfiniteAbsoluteExpiration)`.
  - `Insert(key, value, null, absolute, Cache.NoSlidingExpiration)` becomes `Set(key, value, absolute)`. The
    `DateTime` converts to a `DateTimeOffset` with its own kind, as the old cache read it.
  - `Insert(key, value, null, Cache.NoAbsoluteExpiration, sliding)` becomes
    `Set(key, value, new CacheItemPolicy { SlidingExpiration = sliding })`.
  - A local that holds the cache becomes `MemoryCache.Default` when every use of it is one of the above.
  - The file gets `using System.Runtime.Caching;`, and loses `using System.Web.Caching;` when nothing else in it names
    that namespace.
  - The project gets `System.Runtime.Caching` 10.0.15, the runtime release `binary-formatter-compat` pins. It exists on
    nuget.org and restored in this eval.
- **Left alone, failing to compile:**
  - Dependencies, priorities and removal callbacks.
  - `Add`. It returns the existing item; the match is `AddOrGetExisting` with a hand-built policy.
  - Both expirations at once, which the old cache rejected anyway.
  - Named arguments and other members.
  - The cache passed elsewhere.
  - A controller's `HttpContext.Cache`. That is an instance, where an injected `IMemoryCache` is the ASP.NET Core way.
  - Files importing `Microsoft.Extensions.Caching.Memory`, where `MemoryCache` would be ambiguous.
- Adding a package moves into a shared `ProjectFilePackages.WithPackage`. It also opens a self-closing
  `<Project Sdk="..." />`, which the copy in `javascriptserializer-to-newtonsoft` (ADR 0093) crashed on.

## Consequences

- `quelvo eval --baseline` against the ADR 0093 baseline: 0 regressions and 3 better. The total goes from 213 to 209.
  - `synthetic-platform-module` goes from 7 errors to 5. What remains is `PlatformModule` (`System.Web.Security`,
    `IHttpModule`, `HttpApplication`, `HttpRequest`) and `HttpRequest` in `SignOnClient`.
  - `synthetic-static-context` goes from 25 to 24, and `synthetic-webforms` from 155 to 154.
  - No new errors were reported.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes.
  - Chained, synthetic changes 3 projects of 3 applicable.
  - Chained, NuGetGallery has 5 applicable and changes none: its caches are a controller's `HttpContext.Cache` and an
    injected `_httpContext.Cache`.
  - With each codemod alone it applies to nothing: no project is SDK-style yet.
- Memory limits set in `web.config` `<caching>` do not carry over. The httpcontext-current recipe says where
  `MemoryCache`'s limits come from.
