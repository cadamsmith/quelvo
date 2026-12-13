# 0185: The eval and migrate --build list the packages restored only as .NET Framework builds

Date: 2026-12-10

## Context

The owner chose to port UCDArch, UC Davis's framework that `ucd-purchasing` is built on, as an internal package
(ADR 0102). That was then ruled out by its LICENSE.txt: redistribution and use are "permitted by nonprofit educational or
research institutions for noncommercial use only". Quelvo's corpus is public, and Quelvo is headed for paid use (#114).
So UCDArch is not imported or migrated.

Asked again, the owner chose to treat UCDArch as a third-party package the customer must upgrade or replace, to keep
`ucd-purchasing` in the eval for the compile stage, and to have Quelvo say so loudly.

The signal was already there. NuGet reports NU1701 for each package it can only restore as a .NET Framework build:
"Package 'X 1.0' was restored using '.NETFramework,…' instead of the project target framework 'net10.0'". The project
may then compile against that build and fail when it runs. The eval passes NU1701 as a warning (ADR 0167), and
`DotnetBuilder` printed errors only (`-clp:ErrorsOnly`). So nothing read it, and `ucd-purchasing` looked closer to working
than it is.

## Decision

- **`DotnetBuilder` prints warnings** (`-clp:NoSummary`, quiet verbosity). `BuildOutputParser.FrameworkPackages` reads
  NU1701's package, as `Id Version`, plus `(project)` when restore named a project rather than the solution. One entry is
  kept per package.
- **`BuildOutcome`, `BuildAttempt`, `RunResult` and `MigrateBuild` carry `FrameworkPackages`.**
  - The eval prints the package ids under each entry.
  - The results JSON, and so the baseline, holds the full list.
  - `quelvo migrate --build` prints them under BUILD, with the warning that the app may compile and still fail when it
    runs, and that each must be upgraded or replaced.
- **They are a finding, not a failure.** They don't change `Built`, the stage, or what counts as a regression. A
  package that drops off the list shows in the baseline's diff.

## Consequences

- **Eval against the ADR 0184 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** No stage or error changed.
  The baseline is regenerated with the lists:

  | Entry | Packages |
  | --- | --- |
  | `nuget-gallery` | 68 |
  | `ucd-purchasing` | 56, UcdArch 5.1.0.145 among them |
  | `smartstore-net` | 44 |
  | `ucd-crp` | 30, UcdArch 5.1.1.167 among them |
  | `bonobo-git-server` | 27 |
  | `blogengine-net` | 8 |
  | `synthetic-fat-controller` | 2 (PDFsharp, ELMAH) |
  | the four Fenwick apps, `yafnet-v2` | 1 each |

- `Microsoft.AspNet.Mvc` 5.x is on four of the lists. It most likely comes in through other legacy packages that
  depend on it (UcdArch, Unity.Mvc, SpecsFor.Mvc). Each list is a to-do for package work: what `package-map` can swap
  or drop, and what a person must replace.
- UCDArch is not ported: its license is for noncommercial use only. `ucd-purchasing` and `ucd-crp` stay in the eval for
  the compile stage, and their lists say why they would not run.
