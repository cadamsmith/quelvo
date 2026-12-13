# 0105: `Server.MachineName`, and `MapPath` of a setting read by key

Date: 2026-12-07

## Context

This is the third slice toward building `synthetic-fat-controller` (ADRs 0103, 0104). The unmasked build had two
`Server` errors:
- `AdminController.Whoami` reads `HttpContext.Server.MachineName`.
- `ReportsController` calls `Server.MapPath(configuration["Fleet:ExportFolder"] ?? "~/App_Data/exports")`. That is
  `ConfigurationManager.AppSettings[...]` after `configuration-injection`.

ADR 0091 lets `server-mappath` map a path read at run time through a generated `MapVirtualPath` helper. It took only
a name or a member access as the argument, so this call was left.

## Decision

- **`Server.MachineName` becomes `Environment.MachineName`.** `HttpServerUtility.MachineName` was the machine's name.
  - `mvc-api-moves` rewrites it on `HttpContext.Server`, `HttpContext.Current.Server`, and a controller's own `Server`
    (bare or `this.Server`).
  - It writes `System.Environment` when the file has no `using System;`.
  - Another object's `Server` is left.
- **`server-mappath`'s run-time paths also take:**
  - an indexer read, such as `configuration["Key"]`;
  - a `??` whose left side is a read and whose right side is another read or a string literal.
- **Still left:** text built in place (`+`, interpolation) and any call. `MapVirtualPath` keeps System.Web's behaviour
  for the value it gets. It maps `~` and `~/` paths and throws on anything else, as `Server.MapPath` did for a physical
  path.

## Consequences

- `quelvo eval --baseline` against the ADR 0104 baseline: 0 regressions and no error change. Fat-controller's
  `ChildActionOnly` errors still mask the rest. Its step count goes from 12 to 13, because `server-mappath` now changes
  it, and the baseline is regenerated for that.
- The unmasked fat-controller build goes from 9 errors to 7. Both `Server` errors are gone. Left:
  - `Html.Action`
  - `Session` ×3
  - `Request` in a view ×3
- Wide tier: chained, synthetic's `server-mappath` changes 5 projects instead of 4; the new one is fat-controller.
  NuGetGallery and eShopModernizing are unchanged. All three pass.
