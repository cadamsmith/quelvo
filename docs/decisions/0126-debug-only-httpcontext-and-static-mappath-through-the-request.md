# 0126: Debug-only `HttpContext.Current` reads, `IsDebuggingEnabled`, and `MapPath` in static code through the request

Date: 2026-12-07

## Context

After ADR 0125, static-context had 2 build errors left. The owner chose to finish the app (2026-12-07).

- `SiteSettings.BuildLabel` reads `HttpContext.Current != null && HttpContext.Current.IsDebuggingEnabled` inside
  `#if DEBUG`. The codemods parse with no preprocessor symbols, so that branch is inactive text to them and is never
  rewritten. `dotnet build` (Debug) compiles it. ASP.NET Core has no `IsDebuggingEnabled`. MVC 5 read it from
  `<compilation debug>`, which static-context's Web.config sets to `true` and whose Release and Staging transforms
  remove with `RemoveAttributes(debug)`.
- `RequestInfo.MapPath(virtualPath)` is a public static method that returns
  `HttpContext.Current.Server.MapPath(virtualPath)`. The static `ActivityLog` and `AdminController` call it.
  `server-mappath` gives a static method the environment as a parameter only when every caller is instance code that
  can inject it (ADR 0091), so this call was left.

The other `#if` blocks in the three corpus trees (synthetic, NuGetGallery, eShopModernizing) do not touch `System.Web`.
So only the codemod that rewrites this read is taught to see Debug-only code. Codemods in general still don't see it.

## Decision

- **`httpcontext-current-accessor` also parses a file with `#if` as a Debug build does** (`DEBUG` defined). It takes
  the reads there that fall inside text the default parse treats as inactive. They get the same rewrite as any other
  read.
- **`HttpContext.Current.IsDebuggingEnabled`** becomes `<compilation debug>` from Web.config (`false` when missing):
  - each `Web.X.config` that removes `debug` (`RemoveAttributes(debug)`) or sets only `debug` changes it for its
    environment;
  - environment names map as `webconfig-to-appsettings` maps them, so Release is Production unless there is a
    `Web.Production.config`;
  - the result reads the request's `IWebHostEnvironment`. static-context's becomes
    `!(CurrentHttpContext.Value.RequestServices.GetRequiredService<IWebHostEnvironment>().IsProduction() || ....IsStaging())`;
  - with no transform changing it, the result is `true` or `false`;
  - a transform that changes `<compilation>` any other way leaves the read with a note.
- **`server-mappath`, in static code no instance reaches,** turns `HttpContext.Current.Server.MapPath(...)` into
  `CurrentHttpContext.Value.RequestServices.GetRequiredService<IWebHostEnvironment>()`. It does this only where the
  project has the `CurrentHttpContext` holder (ADR 0096, 0113). It then uses that like an injected environment: a
  path read at run time goes through ADR 0091's `MapVirtualPath` helper. A note says it needs a request, as the old
  call did. `HostingEnvironment.MapPath`, which worked outside a request, is not rewritten this way.

## Consequences

- `quelvo eval --baseline` against the ADR 0125 baseline: 0 regressions, 1 better.
  - **static-context builds:** from 2 errors to 0.
  - The total goes from 156 to 154. All 154 are synthetic-webforms'.
  - 9 of 10 entries build.
  - The baseline is regenerated.
- The migrated static-context also builds in Release, where the `#else` branch is compiled instead. The usings
  added for the Debug-only branch are unused there; they are not errors.
- Wide tier, synthetic pipeline: `server-mappath` changes 6 projects instead of 5, with 1 note (static-context's
  `RequestInfo.cs`). `httpcontext-current-accessor` already changed static-context, so its counts stay. A migration
  of all three corpus trees, before and after this change, differs only in static-context's `SiteSettings.cs` and
  `RequestInfo.cs`. NuGetGallery's one `IsDebuggingEnabled` read is in instance code of a web project, which the
  accessor leaves (ADR 0113).
- `ActivityLog` catches only `IOException`. Every call to it runs in a request, including `Application_Error`, which
  is now middleware (ADR 0116), so the request's services are there.
- Run on .NET 10 Kestrel: the migrated static-context itself, with no database.
  - Release build, Production: the footer reads `build 2.1.0.0`, as the legacy app's did in the corpus recording
    (run 47767343673). That recording ran a Release build, so its Debug branch is not compared with the legacy app.
  - Debug build: the label says "debugging on" in Development, and not in Production or Staging, as Web.config and
    its transforms set `<compilation debug>`.
  - `MapPath` through the request: a request that failed made the `Application_Error` middleware write its line to
    `App_Data/activity.log` under the content root.
- Replaying the recording's requests up to the sign-in against it, beside the legacy responses (5 of 14 exchanges;
  the rest need the database). The status matches on 4 of the 5, and the sign-in page renders. Differences for later
  slices, not changed here:
  - `/Home/Ping` answers 500 where legacy answered 200: EF6 looks for the `BookingsEntities` connection string in an
    application config file, which a .NET 10 app does not have. The `ef6-context-configuration` note leaves that
    switch to hand work (ADR 0043).
  - The sign-in redirects are absolute, with upper-case escapes (ADR 0123).
  - The sign-in page:
    - it has client-side validation attributes, which legacy's Web.config had turned off (the
      `webconfig-to-appsettings` note says so);
    - the checkbox's hidden input and the antiforgery token move to the end of the form;
    - the CSS bundle's hash differs.
- A run signed in, against SQL Server, is the next step, on the corpus CI.
