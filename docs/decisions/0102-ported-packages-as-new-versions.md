# 0102: A ported internal package is consumed as a new version

Date: 2026-12-07

## Context

ADRs 0093 to 0101 ported the net48 `Tidewater.Platform` package. `synthetic-platform-module` builds on .NET 10. Three
corpus apps restore the package at 2.3.0 from `synthetic/.feed`, the stand-in for a company's private feed:
- `synthetic-fenwick-assets`
- `synthetic-fenwick-permits`
- `synthetic-fat-controller`

On .NET 10, the 2.3.0 package still gives assets and permits 3 CS7069 errors each (ADR 0084): their views call
`PlatformLayout`'s `IHtmlString` helpers in the net48 assembly.

The owner chose to treat the port as a new version of the package. That is how a client republishes an internal
package: same id, a new major version on the same feed, and the apps move to it.

## Decision

- **Product: `quelvo migrate --package Id=Version`** (repeatable) says that a package has been ported and published at
  that version.
  - The `package-map` step gets a mapping from the id to itself at that version, ahead of the default map so it wins.
    The default map already does this for EntityFramework.
  - `CodemodPipeline.WithPackages` builds that pipeline.
  - Client package ids are a run input, never entries in the default map.
- **Eval: a corpus entry may list `ported` packages.** Each has an `id`, a `version`, a `path` (the package's source
  folder in the same repo and commit as the entry), a `project` (its project file, relative to that path) and a `feed`
  (the feed folder the entry's `support` already brings along).
- **For an entry with ported packages, the runner works in the entry's own work folder.** Entries stay independent.
  1. It extracts each package's source with the app.
  2. It migrates the source with the default pipeline.
  3. It runs `dotnet pack -p:Version=<version>` into the work copy of the feed. That is the same act as a client
     publishing to its feed.
  4. It migrates the app with `WithPackages`, then builds it.
  - If the pack fails, the entry fails with a reason that names the package. A break in the ported package then shows
    as a regression in every consumer.
- **NuGet's global packages folder.** Restores and packs for such an entry use a packages folder inside the work
  folder (`NUGET_PACKAGES`), with the user's global folder as a fallback (`RestoreAdditionalProjectFallbackFolders`).
  - Every other package restores from the fallback without a download.
  - The ported package is extracted fresh on every run. A shared global folder would keep the first 3.0.0 it saw and
    silently build later runs against a stale package.
- **Assumption: all three consumers move.** The owner's question named assets and permits. `synthetic-fat-controller`
  restores the same 2.3.0 package, and leaving it behind would score the three apps against different packages.
- **`package-map` raises Newtonsoft.Json below 13.0.3 to 13.0.3.** Permits references 12.0.2 directly. The ported
  package depends on 13.0.3 (ADR 0093), so the 12.0.2 reference failed restore with NU1605, a downgrade. NuGet audit
  also flags 12.0.2 as high severity (NU1903, GHSA-5crp-9r3c-p9vr; checked with a scratch restore). The map only
  raises versions, so 13.0.3 and later are left as they are.
- **The ported version is 3.0.0.** It is a new major version, because the package's target framework and its consumers'
  wiring change (ADRs 0096, 0099, 0100, 0101).

## Consequences

- `quelvo eval --baseline` against the ADR 0101 baseline: 0 regressions and 2 better. The total goes from 204 to 198.
  - **`synthetic-fenwick-assets` and `synthetic-fenwick-permits` build**, as their manifests expect. Their 3 CS7069
    errors each are gone.
  - Four entries now build: `platform-module`, `assets`, `permits` and `fenwick-visitors`.
  - `synthetic-fat-controller` is unchanged: 3 errors (`ChildActionOnly` ×2, RZ1031). None of them comes from the
    package.
- The packages folder works as intended.
  - In a kept run (`--keep`), the run's own packages folder held only `tidewater.platform/3.0.0`, and every other
    package came from the fallback.
  - The user's global folder still holds only 2.3.0, and the quelvo-corpus clone has no changes.
- A ported package that fails to build fails its consumers. With the `IHtmlString` codemod taken out of the pipeline
  for one run, assets failed with "ported package Tidewater.Platform 3.0.0 did not pack: 3 distinct error(s) (CS0246
  x3)".
- The wide tier on NuGetGallery, synthetic and eShopModernizing passes, with the same counts. The Newtonsoft.Json
  mapping changes no project that `package-map` did not already change.
- A build does not exercise the runtime wiring each app still needs from the earlier ADRs:
  - `CurrentHttpContext.Configure` (ADR 0096)
  - `UseMiddleware<PlatformModule>` (ADR 0100)
  - cookie authentication (ADR 0101)
  - the `HttpException` status mapping (ADR 0099)

  `synthetic-fat-controller` expects `replayClean`, so replay will catch them when it runs.
- Correction, 2026-12-07: the Decision first said that the ported package "is extracted fresh on every run". That holds
  only while the fallback folder lacks that version. NuGet takes an id and version from a fallback folder before any
  feed. A scratch restore with an empty run folder and a fallback holding `tidewater.platform/3.0.0` resolved it from
  the fallback and extracted nothing. A hand build of a migrated consumer can put 3.0.0 in the user's global folder,
  and every later eval would then silently build against that copy.
  - The runner now fails such an entry before packing, and the reason names the folder to delete.
  - It also refuses a `feed` that is not one of the entry's `support` paths, which the entry's `nuget.config` would not
    name.
  - Today's results are unaffected: the global folder held only 2.3.0.
