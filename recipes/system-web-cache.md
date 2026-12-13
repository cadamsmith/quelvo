# System.Web application cache

## Detect

- `HttpRuntime.Cache`, `HttpContext.Current.Cache`, `HttpContext.Cache`.
- `using System.Web.Caching;`: `Cache`, `CacheDependency`, `CacheItemPriority`, `CacheItemRemovedCallback`,
  `Cache.NoAbsoluteExpiration`, `Cache.NoSlidingExpiration`.
- `<caching><cache>` limits in `web.config`.

## Steps

1. Run `httpruntime-cache-to-memorycache` ([ADR 0094](../docs/decisions/0094-httpruntime-cache-to-memorycache.md)):
   the plain call sites move to `System.Runtime.Caching.MemoryCache.Default`.
2. Run `system-web-caching-shim` right after it
   ([ADR 0172](../docs/decisions/0172-caching-shim-hosting-members-static-module-constructors.md)) for what is left.
   The project gets `SystemWebCaching.cs` in `{RootNamespace}.SystemWebCaching`: a `Cache` over `MemoryCache.Default`
   with System.Web's API (`Insert`, `Add`, the indexer, `Get`, `Remove`, enumeration), `CacheItemPriority`,
   `CacheItemRemovedCallback` and file and key `CacheDependency`. `using System.Web.Caching;` moves to the shim, and the
   remaining application cache reads become `Cache.Current`.
3. `namespace-packages` adds `System.Runtime.Caching` (10.0.16) to a project whose code uses it
   ([ADR 0159](../docs/decisions/0159-shared-failures-caching-allowhtml-web-configuration.md)).
4. Later, when the caching code becomes a service, move it to an injected `IMemoryCache` (or `IDistributedCache` on
   more than one server) and delete the shim.

## Gotchas

- Each project gets its own shim types, because a project codemod can't see its siblings. A library's extension
  methods on its `Cache` don't accept another project's `Cache`: those calls still fail to compile, and the shim's
  note says so. Share one project's shim, or move both to `IMemoryCache`.
- `MemoryCache` tells only `NotRemovable` apart; every other `CacheItemPriority` is Default. An app that relied on
  `Low` items being evicted first loses that order.
- The removed callback's reason maps as: Removed and Expired as they are, a changed monitor is `DependencyChanged`,
  an eviction is `Underused`.
- `web.config` cache limits do not carry over. `MemoryCache` trims under its own `CacheMemoryLimitMegabytes` and
  `PhysicalMemoryLimitPercentage`.
- `SqlCacheDependency` has no shim: use a change token or expiry instead.
- The cache is per process, as System.Web's was. Moving to `IDistributedCache` changes that, and values then need
  to serialize. (Not yet seen in a real app.)

## Verify

- Unit test the shim's contract the app relies on: `Add` returns null and then the existing item, a changed file
  removes its item with `DependencyChanged`, `Remove` returns the item.
- Replay pages twice in a row: the second, cached response must match the legacy one.
