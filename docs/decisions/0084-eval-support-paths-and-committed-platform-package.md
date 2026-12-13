# 0084: Eval entries check out support paths; the synthetic platform package is committed to quelvo-corpus

Date: 2026-12-07

## Context

In the ADR 0082 baseline, three entries stopped at `NU1101` for `Tidewater.Platform` and showed no compile errors:
`fat-controller-app`, `fenwick-assets` and `fenwick-permits`. That made a third of the eval blind. There were two
reasons:

- The package lives in `synthetic/.feed`, a folder standing in for a company's private feed. quelvo-corpus CI filled it
  on Windows with `pack-platform.ps1` (msbuild, then `nuget pack`), and `.gitignore` kept it out of the repo.
  The eval runs on any machine with the .NET SDK, where msbuild for .NET Framework is not available.
- `synthetic/nuget.config`, which lists that folder as a source, sits above each app's folder. The eval runner
  extracted only the entry's folder, so restore saw nuget.org alone.

The owner chose to commit the package rather than leave the entries masked.

## Decision

- **quelvo-corpus commits `synthetic/.feed/Tidewater.Platform.2.3.0.nupkg`**, the package CI built: quelvo-corpus #42.
  - `build-legacy.yml` uploads it as the `tidewater-platform-package` artifact.
  - `.gitignore` un-ignores that one file.
  - The READMEs say to replace it with a new artifact after a change to the module.
  - The apps still restore it from a source that is not nuget.org, as a customer's app would from its private feed.
- **A manifest entry can list `support` paths**: files and folders outside the app folder that its build needs.
  - `CodemodBuildRunner` extracts them with the app, at their repo paths, in the same `git archive`. NuGet finds a
    `nuget.config` in a parent folder of the solution.
  - Codemods still read and write only the app folder.
  - A path with `..` or a backslash fails the entry, and so does a support path on an entry without a path.
  - The three entries list `synthetic/nuget.config` and `synthetic/.feed`.
- **The manifest moves to quelvo-corpus commit `59bddfea96c2bab4896688431eda27698d64f7c5`** (the merge of #42), and the baseline is regenerated at it.

## Consequences

- `quelvo eval --baseline` against the old baseline: 0 regressions, 3 better. The three entries restore and stop at compile:
  - `fat-controller-app`: from 1 error to 7. `AuthorizeAttribute` and `ChildActionOnlyAttribute` are unresolved, there
    is a Razor `RZ1031`, and `System.Web.Mvc` is in `Error.cshtml`.
  - `fenwick-assets`: from 1 error to 8. Bundles, areas, `HttpApplication` and `Error.cshtml`.
  - `fenwick-permits`: from 1 error to 7. Areas, `HttpApplication` and `Error.cshtml`.
- Failure groups now span more entries:
  - `System.Web.Mvc`: 6 entries.
  - `System.Web.Optimization`, `AreaRegistration` and `BundleCollection`: 4 each.
  - `HttpApplication`: 4 as CS0234 and 4 as CS0246.
- The committed package is a binary of synthetic code. CI keeps rebuilding the feed, but nothing checks that the
  committed file matches the module's source. A change to `platform-module` has to replace it by hand.
- The package still targets `net48`, so the apps restore it on .NET 10 with a compatibility warning. Calls into its
  `System.Web` API will surface as errors in the apps once their own errors are fixed. That is the real shape: a
  customer's private package is migrated separately.
