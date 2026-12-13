# 0154: UC Davis CRP joins the corpus and the eval as the tenth real app

Date: 2026-12-10

## Context

Milestone 2 (#3) has the line "Eval suite of 10 to 20 repos in `quelvo-corpus`, with failure grouping and regression
detection between runs". After ADR 0153 the eval had 18 entries, and `quelvo eval` already groups shared failures and
compares against a baseline (ADR 0082). The owner read "repos" as real apps, so the line needed a tenth real app
before it could be ticked: the other nine entries are synthetic apps we wrote ourselves.

ADR 0153 named more apps from UC Davis's family as candidates. Six were checked, and each `LICENSE` is MIT: Dogbert,
Catbert, CRP, Gramps, Recruitments and PTF. The owner chose CRP.

## Decision

- **Import `ucdavis/CRP` (MIT) at `faf33202`** (2026-01-26, the head of `master`; corpus commit `82cfe846`, folder
  `UCD-CRP/`), unmodified.
  - Each of the 1,042 files was checked against upstream's blob hash.
  - Left out: `azure-pipelines.yml` and `docs/` (the university's internal finance integration PDFs and a Word file).
  - Upstream still runs it on .NET Framework, so there is no human port to compare against.
- **It goes into the `Wide tier` workflow and the eval manifest.**
  - Expected outcomes: `builds: true`, `testsPass: false`, `replayClean: false`.
  - `testsPass` is false because upstream's `CRP.Tests` is not in `CRP.sln` and cannot build. It targets .NET 4.0,
    references DLLs from a `Bin/` folder that is not in the tree, and references `..\CRP\CRP.csproj`, which no longer
    exists. Making it build would mean changing the app, and imports stay unmodified.

## Consequences

- **What the corpus gains:**
  - its first app that was never ported and is still maintained on .NET Framework (last commit January 2026);
  - packages no other corpus app has: DotNetOpenAuth (OpenID), Application Insights, RestSharp, StrawberryShake
    (a GraphQL client with code generation), NPOI, Stackify, `recaptcha` and MVC Futures;
  - NHibernate mapped with `*.hbm.xml` files, beside Purchasing's FluentNHibernate.
- **19 entries, 10 of them real apps.** Against the ADR 0153 baseline (SDK 10.0.405): 0 regressions, 0 better, 1 new.
  The baseline is regenerated with it.
- **`ucd-crp` stops at restore with NU1202, and it is a gap in Quelvo.** `recaptcha` 1.0.5 (the old reCAPTCHA helper
  for MVC) only ships `net20` and `net40` builds, and the package map has no rule for it, so it is carried into
  the net10.0 project as is. Restore stops there, so no compile errors are counted yet. The package map today only
  drops packages that ASP.NET Core or .NET 10 already provide, or that served the System.Web pipeline. `recaptcha`
  is neither, but CRP no longer uses it: every use (a captcha filter in `Controllers/Helpers/Filter/Recaptcha.cs`
  and a `GenerateCaptcha` helper) is commented out. So a reference nothing uses blocks the whole migration. How to
  treat a package with no modern build (drop it when no code uses it, swap it, or stop with a finding) is still open.
- **The wide-tier check passes on it** (no codemod throws or changes its own output).
- **`CRP.sln` also lists `CRP.DB.sqlproj`,** a database project that the .NET SDK cannot build. It did not stop
  restore here. It may surface once restore passes.
