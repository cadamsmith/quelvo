# 0150: Bonobo Git Server, BlogEngine.NET and YAF v2 join the corpus and the eval; the eval builds with NuGet's audit off

Date: 2026-12-09

## Context

The eval had ten entries. Only one was a real app, eShopModernizing, and it was built as a modernization demo. The
other nine are synthetic apps that we wrote from our own assumptions (#49). The only other real app in
`quelvo-corpus` is NuGet Gallery, which is scanned and run through the codemods only. The owner was worried that the
corpus is too narrow.

On 2026-11-27 the owner had set aside #49's first wide-tier pass (YAF v2, Bonobo Git Server, BlogEngine.NET) because
none of them matches the profiled apps' shape (#12). On 2026-12-09 the owner reversed that and asked for all three in
both the wide tier and the eval. A match with the profiled apps is no longer the test. The point is breadth: codemods
that are only ever checked against our own apps and one demo will pass the eval and then fail on the next real app.
This is the "Eval suite of 10 to 20 repos" line of #3.

ADR 0146 kept real apps out of the eval until one problem was settled. NuGet's restore audit (NU1901 to NU1904) reads
vulnerability advisories from nuget.org, which change with no change to the app or to Quelvo, so the baseline would
show regressions nobody made. Leaving those codes out of the comparison is not enough. In an app that turns
warnings into errors, a new advisory stops restore, and the build fails before any other error can be counted.

## Decision

- **Three public apps, imported unmodified into `quelvo-corpus`** (corpus commit `bfda500`). Each `UPSTREAM.md` records
  the source commit, what was taken and what was left out, the shape, and the secret sweep.
  - **Bonobo Git Server** (MIT): MVC 5 on .NET Framework 4.6, Windows/cookie/WS-Fed sign-in through OWIN, EF6 on
    SQLite, Unity, an MSTest project. Its bundled Git for Windows binaries are left out.
  - **BlogEngine.NET** (MS-RL, stated in upstream's README; no licence file): Web Forms mixed with Razor on 4.5, Web
    API, no EF, an MSTest project. It is also the planned second deep-tier app; importing it does not run or record it.
  - **YetAnotherForum.NET `v2.31.16`** (Apache-2.0): Web Forms at scale on 4.7.2, ServiceStack OrmLite, Autofac. 18 of
    its 19 projects are already SDK-style, so it also tests that codemods leave modern projects alone.
- **All three are in the `Wide tier` workflow and in `evals/manifests/corpus.json`.**
  - Expected outcomes follow the manifest's rule: `builds: true` for all three.
  - `testsPass: true` for Bonobo and BlogEngine, which have test projects.
  - `replayClean: false` for all three, since none of them is run.
  - BlogEngine's entry takes `BlogEngine.NET/lib` as a support path for the three assemblies it references from there.
- **The eval builds with `-p:NuGetAudit=false`.**
  - `DotnetBuilder` gains a `nuGetAudit` switch, and `quelvo eval` turns it off.
  - A global property overrides the app's own setting without touching its files. The audit no longer runs, so
    advisory data can't stop a restore or move the baseline.
  - `quelvo migrate --build` keeps the audit on. For a person migrating an app, a known vulnerability is a finding
    (ADR 0146), and the loop's fixers still may not change audit or warning settings.

## Consequences

- **Thirteen entries, four of them real apps.** Against the old baseline (corpus `bfda500`, SDK 10.0.405): 0
  regressions, 0 better, 3 new. None of the new three builds yet:

  | Entry | Distinct errors | Largest groups |
  | --- | --- | --- |
  | `bonobo-git-server` | 315 | CS0246 ×99, CS0501 ×59, CS1520 ×59, CS0616 ×39 |
  | `blogengine-net` | 4 | CS1028 ×4 |
  | `yafnet-v2` | 357 | CS0246 ×356 |

  The first failure groups across entries are `System.Web.UI` and `HttpApplication`, shared by the two Web Forms apps.
  BlogEngine's 4 errors are those MSBuild reached. Other projects can fail behind them once these are fixed.
- **The eval says nothing about vulnerable packages.** Advisories matter for a customer's app, not for whether Quelvo
  regressed. `quelvo migrate --build` still reports them.
- **NuGet Gallery's stated reason for staying out of the eval is gone.** Adding it is the owner's call.
- **The eval runs whichever `dotnet` is first on `PATH`.** App folders sit outside this repo, so its `global.json`
  does not pin them. On a machine where that `dotnet` has no .NET 10 SDK, the tests run on another SDK and can abort.
  On 2026-12-09, SDK 11.0.100's test host crashed on static-context and the baseline showed a false regression. Run
  the eval with a .NET 10 SDK first on `PATH`.
- **YAF has paths that differ only by case** (`controls/` and `Controls/`, and others). The corpus keeps them as
  upstream has them. On a case-insensitive file system they check out into one folder, as on Windows.
- **The 2026-11-27 decision in #49 is replaced by this one.** The second wide-tier pass (SmartStoreNET, Orchard,
  Umbraco 8) stays unscheduled.
