# 0211: Shims for HostingEnvironment, sync Azure Storage calls and MvcCheckBoxList

Date: 2026-12-12

## Context

ADR 0209 moved four items in #298's triage from agent work to shims. Each one now has a codemod:

- `HostingEnvironment.RegisterObject`/`UnregisterObject`/`QueueBackgroundWorkItem` and `IRegisteredObject`:
  Umbraco.Core, SmartStore.Core/Services, Orchard, NuGet Gallery's web project.
- The sync `CloudTable` calls that WindowsAzure.Storage 9.3.3 has only on .NET Framework: 12 of NuGetGallery.Core's
  16 errors, plus a `SnapshotAsync(token)` overload.
- `HttpCookieCollection` and `SessionStateItemCollection` (SmartStore).
- `MvcCheckBoxList`'s helper (Bonobo's views; the package was dropped by ADR 0204).

## Decision

- **`system-web-hosting-shim`** writes `{RootNamespace}.SystemWebHosting`, with `IRegisteredObject` and a
  `HostingEnvironment` that has `RegisterObject`, `UnregisterObject`, both `QueueBackgroundWorkItem` overloads and
  `InitiateShutdown`. `using System.Web.Hosting;` becomes a using of that namespace in files that use them. It runs
  after `hosting-environment-static-accessor`, which no longer notes these members.
  - **Shutdown works as it did under IIS:** `Stop(false)` on every registered object, a wait while any stay
    registered, then `Stop(true)` on the rest. Background work sees its token cancelled and is waited for, and work
    queued after shutdown has begun is dropped.
  - **One registry for every project's copy.** Each project gets its own types, like the caching shim (ADR 0172).
    The objects go in the app domain's data, keyed by a string and typed only with BCL types, so one call stops every
    project's objects.
  - **It hooks `ApplicationStopping`, not a hosted service** as ADR 0209 sketched. It is called as
    `Configure(app.Lifetime.ApplicationStopping, app.Lifetime.StopApplication)`, so a library needs no hosting
    package. A `Program.cs` written by `global-asax-program` gets that line; any other project gets a note.
  - **Accepted differences:**
    - The wait is 30 seconds by default, ASP.NET Core's shutdown timeout, not IIS's 90. `ShutdownTimeout` can be set.
    - An app that never calls `Configure` runs background work but never stops its objects.
    - Work-item exceptions go to `Trace`, not the event log.
  - **Test projects are left alone,** as `httpexception-shim` leaves them (ADR 0099). With a copy of its own,
    Umbraco.Tests' `((IRegisteredObject)_mainDom).Stop(false)` would compile and then fail at run time, because each
    copy is its own type. Left alone, it stays a compile error that points at itself.
- **`azure-storage-sync-shim`** writes `AzureStorageSync.cs`, an internal class of extension methods in the project's
  root namespace, in a project on `WindowsAzure.Storage` that calls one of the missing members. Call sites don't
  change; files outside the root namespace get a `using`.
  - **The members:** `Execute`, `ExecuteBatch`, `ExecuteQuery` (typed and dynamic), `CreateIfNotExists`,
    `DeleteIfExists`, `Exists`, `Create`, `Delete`, and `SnapshotAsync(CancellationToken)` on `CloudBlob`.
  - **`ExecuteQuery` reads segments lazily,** as the old call did, and stops at the query's `Take` count.
  - **Accepted difference:** each call blocks a thread while it waits. ASP.NET Core has no synchronization context,
    so it doesn't deadlock.
- **`mvc-checkbox-list-shim`** writes `MvcCheckBoxList.cs` in a web project whose views use the package. It holds
  `Position` in `MvcCheckBoxList.Model` and the two `CheckBoxListFor(..., Position)` overloads in the global namespace,
  where the package had them, so views don't change.
  - **Same markup as the package.** Checked against the package's 1.4.5 build: the same attributes in the same order,
    the input and then its label, and `<br/>` for vertical. Rendered in a scratch app, a post binds back to the
    `Guid[]`.
  - **Accepted differences, each visible in a replay:**
    - An id's number counts from 0 on each request. The package's counter ran for the life of the process.
    - Label text is HTML-encoded. The package wrote it raw, which allowed markup injection through a user's display
      name.
    - The list property's unobtrusive validation attributes are not rendered.
  - **Only the overloads Bonobo uses.** A call to another one (`HtmlListInfo`, HTML attributes, disabled values) fails
    to compile at the call.
- **`HttpCookieCollection` and `SessionStateItemCollection` wait for the fake-context spike.**
  - Outside test projects, the six apps use them only in the spike's own subjects: SmartStore's `FakeHttp*` classes,
    and Orchard's request and response wrappers and `MvcModule`.
  - The test projects that use them (NuGet Gallery's and Umbraco's) use them to build mock contexts, and the spike's
    route decides those too.
  - If the owner picks the System.Web adapters route, the adapters provide these types, and a shim would collide with
    them.

## Consequences

- **Eval:** 0 regressions; NuGet Gallery, Bonobo, SmartStoreNET, Umbraco 8 and Orchard 1.10 are better. Baseline
  regenerated.
  - NuGetGallery.Core: 16 errors → 2. The 2 left are the `IResponseCookies` indexers. It still holds back 14 projects.
  - Bonobo: 26 shown errors → 20. Every `MvcCheckBoxList` error is gone from its views.
  - SmartStore.Core, Umbraco.Core and Orchard's CommandHost: their `System.Web.Hosting` and `IRegisteredObject`
    errors are gone.
- **The common-shapes bar:** 210 causes and 9,267 errors → 208 causes and 9,184 errors. Leaving test projects alone
  costs 3 of the 86 errors it would otherwise remove: their `IRegisteredObject` casts stay compile errors.
- **Replay noise to filter** once Bonobo is recorded: checkbox ids and encoded labels.
