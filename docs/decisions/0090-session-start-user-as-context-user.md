# 0090: `User` in `Session_Start` becomes `context.User`

Date: 2026-12-07

## Context

After ADR 0089, three eval entries each had one error left: `HttpApplication` in `Global.asax.cs`
(`synthetic-fenwick-assets`, `-permits` and `-visitors`). The template starter's `Session_Start` is:

```csharp
Session["DisplayName"] = User != null && User.Identity.IsAuthenticated ? User.Identity.Name : "Guest";
```

ADR 0080 makes request events middleware only when their bodies use no `HttpApplication` member, and `User` is one. So
the global class stayed, and so did its base class `HttpApplication`.

In MVC 5, `HttpApplication.User` is `Context.User`. `Session_Start` ran when session state was acquired, after
authentication, so `User` was the request's principal: `HttpContext.User` on ASP.NET Core. `Application_BeginRequest` ran
before authentication, when `User` was still null. ASP.NET Core's `context.User` is never null, so moving
`BeginRequest`'s `User` would change what checks like `User == null` return.

## Decision

- **In `Session_Start`, a bare `User` becomes `context.User`**, in both the session key and the stored value. A member
  that only happens to be named `User` (`Accounts.User`) is left. Everything else ADR 0080 checks still applies.
- **A note says the middleware sees the signed-in user only once `UseAuthentication` runs before it.** `Program.cs`
  configures no sign-in scheme (ADR 0076), so until one is added, every new session sees an anonymous user. In the
  template, that means `"Guest"`.
- **`User` in `Application_BeginRequest` stays refused**, with the existing note.

## Consequences

- `quelvo eval --baseline` against the ADR 0089 baseline: 0 regressions, every entry at the same stage (ADR 0082).
  The `HttpApplication` error is gone from all three entries. No error is left in `Global.asax.cs` or `Program.cs` in
  any of them, so the static class with the `context.User` middleware compiles. Errors that were not reported before
  now appear:

  | Entry | Before | After | Now reported |
  |---|---|---|---|
  | `synthetic-fenwick-visitors` | 1 | 1 | `HttpContext` in `Infrastructure/ExportFiles.cs` |
  | `synthetic-fenwick-assets` | 1 | 4 | the same, and `IHtmlString` (`CS7069`) in `_Layout` and `_LoginPartial` |
  | `synthetic-fenwick-permits` | 1 | 7 | the same, and `JsonRequestBehavior` three times in `LookupController` |

  Across all ten entries the total goes from 212 to 221. The counts were lower bounds:
  - Before this change, these entries failed only on declaration-level errors: usings, base types and attributes.
  - Once `Global.asax.cs`'s base class was gone, errors in method bodies and views appeared.
  - Clearing an entry's last declaration-level error is likely to do the same again.
- The `CS7069` errors come from the net48 `Tidewater.Platform` package's `System.Web` API. ADR 0084 expected them once
  the apps' own errors were fixed. Visitors does not use that package.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. With each codemod alone, nothing changes, because
  `Session_Start` is still held back by `AutofacConfig` in that mode. Chained, two counts change:
  - `non-controller` applicable goes from 57 to 60. The three rewritten `Global.asax.cs` files now mention
    `ControllerActionDescriptor`, which contains "Controller".
  - `views-webconfig-to-viewimports` notes go from 5 to 2. The views print `Session["DisplayName"]`, which the code now
    stores with `SetString`, so the "must use Session.SetString" note is no longer needed (ADR 0080).
- Visitors is one method-body error from building. `ExportFiles.Write` calls
  `HttpContext.Current.Server.MapPath(AppSettings.ExportFolder)`, a path from configuration that `server-mappath`
  (ADR 0081) leaves alone.
