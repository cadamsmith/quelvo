# 0153: UC Davis Purchasing joins the corpus and the eval, at its last commit before its own team's port

Date: 2026-12-09

## Context

The owner asked for public repos with legacy .NET packages and patterns that the corpus did not yet have. An
inventory of every package and project reference in `quelvo-corpus` showed none of these: NHibernate, Castle Windsor,
Ninject, StructureMap, Enterprise Library, NLog, Dapper, SignalR, Hangfire, Quartz, NServiceBus, MvcSiteMapProvider,
PagedList, T4 templates, SQL session state and others. Code searches for those packages in legacy `packages.config`
files returned about 1,100 repos. Repos that matched several patterns, or rare ones, were checked for licence,
fork status and size.

The strongest result was UC Davis's GitHub organisation: a family of line-of-business apps written by the
university's own IT team since 2011 on one in-house stack. Some of them (Purchasing, Peaks, Sloth) have since been
moved to modern .NET by the same team, so the port is in their git history. The owner chose Purchasing.

## Decision

- **Import `ucdavis/Purchasing` (MIT) at `4f5c2a0d`** (corpus commit `cebfa6b`, folder `UCD-Purchasing/`), unmodified.
  - That commit is the first parent of PR #454 "Net6Upgrade" (`0d73b61b`, 2022-08-17), so it is the last legacy
    state of `master`.
  - Left out: the six publish profiles, the pipeline file, `CODEOWNERS` and an upgrade log.
  - The port is not imported. `UPSTREAM.md` names its commits, as ground truth for later comparison.
- **It goes into the `Wide tier` workflow and the eval manifest.** It expects `builds` and `testsPass` (an MSTest
  project with 3,024 test attributes), but not `replayClean`.

## Consequences

- **What the corpus gains:**
  - stacks that no other corpus app has: NHibernate 3.3 with FluentNHibernate, Castle Windsor, Ninject, Dapper,
    MvcContrib, Lucene.Net, NEST, SendGrid and Azure WebJobs;
  - the closest public match yet to a typical in-house line-of-business app: CAS sign-on, a shared in-house toolkit (UcdArch),
    ELMAH and a large test suite.
- **18 entries, 9 of them real apps.** Against the ADR 0152 baseline (SDK 10.0.405): 0 regressions, 0 better, 1 new.
- **`ucd-purchasing` stops at 6 errors, all in `Purchasing.Core`, and Quelvo caused them.**
  - The `configuration-injection` codemod (#26 rank 6) rewrote the library's `ConfigurationManager` reads to an
    injected `Microsoft.Extensions.Configuration.IConfiguration` (CS0246 `IConfiguration`, CS0234
    `Microsoft.Extensions`).
  - It is a single-file codemod, so it never adds the package. A web project gets it from the Web SDK; a class
    library does not.
  - Every project that depends on `Purchasing.Core` is blocked behind it.
  - The fix belongs in the codemod layer: add `Microsoft.Extensions.Configuration.Abstractions` to a non-web project
    whose code the codemod changed. No synthetic app or earlier real app showed this.
- **Upstream's solution lists `PurchasingTP.AzureDb.sqlproj`, which was never committed.** That is the same
  missing-project shape as Chiro GAP (ADR 0152). Here it did not stop restore.
- **More of the UC Davis family can follow:** Dogbert, Catbert, CRP, Gramps and others on UcdArch, and Recruitments
  and PTF on Web Forms with .NET 3.5. All are MIT.
