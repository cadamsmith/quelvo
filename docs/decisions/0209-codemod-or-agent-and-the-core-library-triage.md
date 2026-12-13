# 0209: Mechanical first, and #298 becomes a triage

Date: 2026-12-12

## Context

Issue #298 asked for 3 of the 6 common-shapes apps' core libraries to compile in the eval. The eval has no LLM stage
(ADR 0074), so that bar could only be met by codemods. After ADR 0208, what blocks the core libraries looked like
judgment work. Examples: fake `HttpContextBase` subclasses, view engines, `IRegisteredObject`, synchronous Azure Table
calls, Membership, SQL CE.

The owner set the rule in question rounds on 2026-12-12, then revised it on PR #302:
- **Not everything has to be a codemod.** The agent loop (a Milestone 2 line on #3) exists for what truly needs judgment.
- **But mechanical changes come above everything else,** and agent recipe work should stay low.
- **Full fidelity isn't required either.** Some legacy behaviour is inconsequential.

## Decision

- **Mechanical first.**
  - A codemod or a shim wherever the change can be made mechanically, in any number of apps, even where it first
    looks like a judgment call.
  - The agent, with a recipe, gets only what can't be made mechanical.
- **How faithful to be is decided case by case.**
  - Keep the legacy behaviour that matters: data formats, stored tokens, background work finishing before shutdown.
  - A simpler conversion that changes inconsequential behaviour is fine, and the replay differences it causes are
    filtered out as accepted noise.
  - Each codemod or shim says which differences it accepts.
- **#298's bar.** #298 is done when every core-library blocker is triaged, in a table on the issue, as one of:
  - codemod or shim (merged, or named for a following PR);
  - agent work with a recipe (these become the first eval cases for **Agent loop for mechanical changes**);
  - waiting on decision (a `proposed` issue);
  - out of scope for Milestone 2.
- **Three codemods in this change:**
  - **`aspnetcore-request-members` reads more literal server variables** (6 apps use `ServerVariables`):
    - `REMOTE_ADDR`/`REMOTE_HOST` → `Connection.RemoteIpAddress?.ToString()`; `LOCAL_ADDR` → `LocalIpAddress`.
    - `SERVER_NAME` → `Host.Host`; `SERVER_PORT` → `Connection.LocalPort`.
    - `HTTPS` → `"on"`/`"off"`; `REQUEST_METHOD` → `Method`.
    - The `*_USER` variables → `User.Identity?.Name ?? ""`, since IIS gave `""` for an anonymous user.
    - Accepted difference: `REMOTE_HOST` is the address, not a reverse-DNS name. IIS gave the address too unless
      reverse lookups were turned on.
  - **`url-token-shim`** (NuGet Gallery, SmartStoreNET, GeCo): `HttpServerUtility.UrlTokenEncode/Decode` and
    `Server.UrlToken*` become `UrlToken.Encode/Decode`.
    - It's an `internal` class written to each project, in System.Web's exact format: the count of `=` padding
      characters as a last digit.
    - Here the format matters. `WebEncoders.Base64UrlEncode` drops that digit, so stored tokens and blob paths would
      stop matching.
  - **`azure-storage-apm`** (NuGet Gallery): `Task.Factory.FromAsync` over the old SDK's `Begin*/End*` pairs becomes
    `*Async`.
    - Only in files that import `Microsoft.WindowsAzure.Storage`, and only for the SDK's operations. Other APIs'
      pairs, such as an `IHttpAsyncHandler`'s, have no twin.
- **Shims and codemods for the next PRs,** each moved out of the agent's column:
  - **A `HostingEnvironment` shim** (Orchard, SmartStore, Umbraco):
    - `RegisterObject`/`UnregisterObject` go through a hosted service that calls `Stop(false)` at shutdown, waits
      while objects stay registered, then calls `Stop(true)`, as IIS did.
    - `QueueBackgroundWorkItem` runs work that shutdown waits for.
  - **Synchronous `CloudTable.Execute/ExecuteQuery`** (NuGet), as extension methods over the async calls.
    `ExecuteQuery` reads every page. Accepted: threads are blocked while they wait, which costs throughput under load
    but changes no result.
  - **`action-result-execute` extended** (Bonobo): `OutputStream` → `Body` with async writes, `End()` → `return`, and
    a controller's `OnException` becomes an exception filter on that controller.
  - **Shims for `HttpCookieCollection` and `SessionStateItemCollection`** (SmartStore), and for **`MvcCheckBoxList`'s
    helper** (Bonobo), rendering the same markup.
- **A spike for the fake `HttpContextBase` subclasses** (SmartStore, Orchard). It tries two mechanical routes:
  subclassing `DefaultHttpContext`, and keeping only those classes on Microsoft's System.Web adapters. The owner then
  picks.
- **Agent work, with recipes:**
  - `custom-view-engines` (Orchard).
  - `di-container-to-builtin`, extended for container filter providers (Bonobo).
  - `webforms-to-razor-pages` for the Web Forms types in BlogEngine.Core.
  - `fake-http-context-subclasses`, until the spike decides.
  - `bundling-replacement` gains an item's own `IItemTransform`, to be filed as a DragonBundles gap if needed.
  - `package-and-build-fixes` notes dropped MVC 5 add-ons in views.
- **Waiting on decision:** Membership (#238), LINQ to SQL (#241), CAS single sign-on (#300), SQL CE (#301).
- **Out of scope:** SmartStore.WebApi.Client, a WinForms desktop tool; WCF service hosting (ADR 0174, #257).
- **NUnit 2 / MSTest v1-only test attributes** (6 apps) get a codemod in a later PR.

## Consequences

- **NuGet Gallery:** build errors 27 → 16. All 11 errors the three codemods target are gone. What is left in
  `NuGetGallery.Core` is the synchronous Table calls (shim next), the `IResponseCookies` indexer, an overload and a
  logging argument.
- **Elsewhere:** YAF.NET, SmartStoreNET and Umbraco each lose 1 to 3 errors.
- **Eval:** 0 regressions.
- **Some shims are single-app,** such as SmartStore's collections. That's the price of keeping the agent's work small.
- **Accepted differences need a home in replay.** Replay must learn to ignore the differences a shim accepts, as it
  already does for other noise. Without that, the accepted differences show up as failures.
