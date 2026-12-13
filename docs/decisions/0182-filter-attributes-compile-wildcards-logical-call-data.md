# 0182: FilterAttribute filters become filter attributes, compile wildcards are expanded, logical call data goes through AsyncLocal

Date: 2026-12-10

## Context

Three decision-free shapes, picked for a batch:

- **Hand-written MVC 5 filters on `FilterAttribute`**: `: FilterAttribute, IActionFilter` (or `IAuthorizationFilter`,
  `IResultFilter`, `IExceptionFilter`). There are 33 classes: SmartStoreNET 27, NuGet Gallery 4, UC Davis CRP 1,
  `ucd-purchasing` 1 (`IpFilter`).
  - ASP.NET Core has the same interfaces, methods and context types, except that `AuthorizationContext` is
    `AuthorizationFilterContext`.
  - It has no `FilterAttribute`. That class's `Order` defaulted to -1 and ran lower first. SmartStore sets it
    (`[LanguageSeoCode(Order = 1)]`, `[SetWorkingCulture(Order = 2)]`).
  - ASP.NET Core's counterpart is `IOrderedFilter`, and a filter without it counts as 0.
- **`sdk-style-conversion` skipped finding the files the old project did not compile** whenever it compiled any
  wildcard. NuGet Gallery's Core project compiles `Properties\AssemblyInfo.*.cs`, so a stale `IAppConfiguration.cs`,
  which only `NuGetGallery.Services` compiled, now compiled in Core too and failed (CS0246 `LuceneIndexLocation`,
  `StorageType`).
- **`CallContext.LogicalGetData/LogicalSetData`** in NuGet Gallery's `EntitiesConfiguration`. This is EF6's documented
  way to suspend an execution strategy. `System.Runtime.Remoting.Messaging` is gone on .NET 10.

## Decision

- **A new project codemod, `filter-attribute-filter`,** runs after `authorize-attribute-filter`:
  - `FilterAttribute` → `Attribute`.
  - When the class reads `Order`, or a use of it or of a subclass sets it, the class also gets `IOrderedFilter` and
    `public int Order { get; set; } = -1;`. The app's filters keep their order relative to each other.
  - `AuthorizationContext` parameters, in the class and its subclasses in the project, → `AuthorizationFilterContext`.
  - `c.RequestContext.HttpContext` on a filter-context parameter → `c.HttpContext`.
  - A class that declares its own `Order` or uses `AllowMultiple` is left, with a note. Context members ASP.NET Core
    lacks (`Controller`, `HttpContextBase`'s members) are left to other rewrites.
- **`sdk-style-conversion` expands a `Compile` wildcard in the project's own folder** with MSBuild's rules (`*` and
  `?` within a segment, `**` across folders, case-insensitive) before it works out which files on disk were not
  compiled. A wildcard that leaves the folder (`..`) or uses a property still skips that, with the note.
- **A new project codemod, `logical-call-data`:**
  - `CallContext.LogicalGetData(n)` / `LogicalSetData(n, v)` → `LogicalCallData.GetData(n)` / `SetData(n, v)`.
  - The project gets a generated `LogicalCallData` in its root namespace: an `AsyncLocal` holding an immutable
    dictionary.
  - A file that uses another `CallContext` member (`GetData`/`SetData`, the thread's data, which did not flow;
    `FreeNamedDataSlot`) is left, with a note.

## Consequences

- The generated holder was checked on .NET 10 in a scratch console project (nullable off, warnings as errors):
  - It compiles.
  - A child task sees the parent's value.
  - A value the child sets does not flow back to the parent.
  - An unset name reads null, so `(bool?)GetData(n) ?? false` is false.

- **Eval against the ADR 0181 baseline (SDK 10.0.405): 0 regressions, 3 better, 0 new.** The baseline is regenerated.
  - `nuget-gallery` goes from 17 to 14 distinct errors. The stale `IAppConfiguration.cs` is excluded from Core (its
    `LuceneIndexLocation` and `StorageType` errors), and `EntitiesConfiguration` uses `LogicalCallData` (the
    `Remoting.Messaging` error).
  - `smartstore-net` goes from 154 to 149: SmartStore.Core's `PermissionAttribute`.
  - `ucd-purchasing` goes from 19 to 15: its `IpFilter`.
  - `ucd-crp` takes one more step (its `RequireOpenId` filter). Its build stops earlier.
- The first run caught a false refusal: `[AttributeUsage(..., AllowMultiple = false)]` on the class counted as using
  `FilterAttribute.AllowMultiple`. Named attribute arguments no longer count, and a test covers it.
