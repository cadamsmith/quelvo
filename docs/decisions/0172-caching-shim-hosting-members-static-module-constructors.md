# 0172: A System.Web.Caching shim, the rest of HostingEnvironment, modules with static constructors, two forwarded packages

Date: 2026-12-10

## Context

After ADR 0171, the largest groups of eval errors that are in scope and don't wait on the owner were:
- `System.Web.Caching` in BlogEngine.Core and SmartStore.Core;
- `System.Web.Hosting` members in SmartStore.Core;
- modules `ihttpmodule-to-middleware` left;
- CS1069 forwarded types in BlogEngine.

The owner picked all four for one PR in two rounds of questions. A planned fifth slice was dropped: the `<compilation debug>` reads turned out to read `OptimizeCompilations` and `CodeSubDirectories`, not `Debug`.

`httpruntime-cache-to-memorycache` (ADR 0094) rewrites call sites. BlogEngine.Core's `CacheBase`/`CacheProvider`
instead carries `CacheDependency`, `CacheItemPriority` and `CacheItemRemovedCallback` in its own public API, and 14
callers pass `Cache.NoAbsoluteExpiration` and `CacheItemPriority.Low` through it. SmartStore.Core declares extension
methods on `Cache`. Call-site rewrites can't reach either. The owner chose a project-local shim, as ADR 0099 did for
`HttpException`.

## Decision

- **`system-web-caching-shim`** runs right after `httpruntime-cache-to-memorycache`, on what it left. The project
  gets `SystemWebCaching.cs` in `{RootNamespace}.SystemWebCaching`, plus a `System.Runtime.Caching` reference.
  - The shim namespace is a sub-namespace, so a project type named `Cache` doesn't clash.
  - `using System.Web.Caching;` becomes a using of the shim's namespace. A qualified `System.Web.Caching` becomes the
    `global::` shim name.
  - The application cache that is left becomes `Cache.Current`: `HttpRuntime.Cache`, `HttpContext.Current.Cache`, and
    `CurrentHttpContext.Value.Cache` that the accessor wrote.
  - **`Cache`** works over `MemoryCache.Default`, and every instance is the same cache.
    - `Insert` and the indexer map to `Set`, and `Add` to `AddOrGetExisting`. `Add` returns the item that was there,
      or null when it adds, as before. `Get` and `Remove` keep their meaning. `Count` and the memory limits come from
      `MemoryCache`.
    - Enumeration gives a snapshot of `DictionaryEntry` items.
    - `NoAbsoluteExpiration` and `NoSlidingExpiration` keep their values.
  - **`CacheItemPriority`** keeps all seven System.Web values, but `MemoryCache` only tells `NotRemovable` apart, so
    every other priority is Default (the owner's choice).
  - **`CacheItemRemovedCallback`** runs through `CacheItemPolicy.RemovedCallback`. Removed and Expired map as
    they are, a changed monitor reports `DependencyChanged`, and an eviction reports `Underused`.
  - **`CacheDependency`** on files is a `HostFileChangeMonitor`, and on cache keys a `CacheEntryChangeMonitor`. Each
    can serve one item, as before.
  - The shim file is `#nullable disable`, as System.Web's API was.
  - A project that already has the shim is left.
- **`hosting-environment-static-accessor`** (ADR 0171) takes more `HostingEnvironment` members, in the same scope: a
  library anywhere, a web project only in static code. The holder gets three members:
  - `IsHosted` → `CurrentWebHostEnvironment.IsConfigured`: true exactly when the web app called `Configure` (the
    owner's choice). Tests and tools that load the library see false, as they did.
  - `ApplicationPhysicalPath` and `HttpRuntime.AppDomainAppPath` → `CurrentWebHostEnvironment.ApplicationPhysicalPath`:
    the content root ending in one separator, as both old values did.
    - It is exact in every use, so ADR 0171's rule (only as `Path.Combine`'s first argument) is replaced.
    - SmartStore's `DirectoryHasher` uses it in `StartsWith` and `MakeRelativePath`.
  - `IsDevelopmentEnvironment` → the holder's `IsDevelopmentEnvironment`: the Development environment.
  - Left with a note: `RegisterObject`, `UnregisterObject`, `QueueBackgroundWorkItem` (closest:
    `IHostApplicationLifetime` or a hosted service), `VirtualPathProvider` (closest: file providers and
    `IFileProvider.Watch`), and `ApplicationVirtualPath` (the path base belongs to each request).
- **`ihttpmodule-to-middleware`** (ADR 0100) converts a module that has a static constructor. A static constructor
  runs once, as before, and doesn't clash with the constructor the codemod adds. Instance constructors still leave
  the module. This converts BlogEngine's `Security` and SmartStore's `SmartUrlRoutingModule`. BlogEngine's `Right`
  (instance constructors) and `CompressionModule` (`PreRequestHandlerExecute`) stay left, with their notes.
- **`forwarded-type-package`** adds `System.CodeDom` and `System.Drawing.Common` at 10.0.16. Drawing.Common throws
  `PlatformNotSupportedException` off Windows (since .NET 6), so its fix says so.

## Consequences

- **Eval against the ADR 0171 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `blogengine-net` 277 → 238 distinct errors: the caching shim, the forwarded types, and the `Security` module.
  - `smartstore-net` 168 → 154: the caching shim, and 4 of SmartStore.Core's 8 `System.Web.Hosting` files
    (`IMergedData`, `DirectoryHasher`, `WebAppTypeFinder`, `CommonHelper`).
- The shim was checked on .NET 10 with a scratch console app, on a library the pipeline migrated:
  - `Add` returns null, then the existing item.
  - A changed file removes its item, and the callback gets `DependencyChanged`.
  - `Remove` returns the item.
- Each project gets its own shim types, because a project codemod can't see its siblings:
  - SmartStore.Web.Framework's calls to SmartStore.Core's `Cache` extension methods pass its own `Cache`, so they
    still fail to compile.
  - So do BlogEngine.NET's `RecaptchaControl` and `MonthList`.
  - The shim's note says so.
- MemoryCache evicts under memory pressure by its own rules. An app that relied on Low items going first loses that
  ordering.
