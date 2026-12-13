# 0210: BlogEngine.NET replaces Chiro GAP among the common-shapes apps

Date: 2026-12-12

## Context

ADR 0201 measures the Milestone 2 line "Cover the common shapes" by the root causes shared by 3 or more of six real
apps. ADR 0205 made them NuGet Gallery, Bonobo, SmartStoreNET, Chiro GAP, Umbraco 8 and Orchard 1.10.

Chiro GAP's back end is WCF services:
- `Chiro.Cdf.ServiceModel`, `UnityWcfExtensions`, `Chiro.Gap.Services`, and `ServiceSecurityContext` in `UpdateApi`.
- Hosting WCF services is out of scope until there is demand (ADR 0174, #257).
- It also signs in through CAS (#300).

So a large part of Chiro can't count toward a line about MVC, Web API, class libraries and EF6. The owner chose to
swap it out on 2026-12-12.

## Decision

- **Chiro GAP leaves the common-shapes six but stays in the eval.**
  - It no longer has `commonShapes` in `evals/manifests/corpus.json`.
  - It still catches regressions in the WCF-client, `client-validation` (ADR 0208) and solution-folder (ADR 0207)
    work.
- **BlogEngine.NET takes its place.**
  - It's already imported and licence-checked, has Web API and class libraries, and is the second deep-tier app (#49),
    so work on it counts twice.
  - Its pages are mostly Web Forms, so it adds less MVC surface than an MVC-first app would.
- **The bar stays at 3 or more of six.**

## Consequences

- **The bar:** 194 causes and 8,453 errors (after ADR 0209's codemods) become **210 causes and 9,267 errors**. In all
  six apps: `HtmlHelper`, `HttpContext`, `VirtualPathUtility`, `HttpApplication` and CS5001.
- **BlogEngine.Core** is the app's one failed library, holding back 2 projects with 238 errors. Most wait on
  decisions:
  - LINQ to SQL (#241): 48 `System.Data.Linq` errors.
  - Membership (#238).
  - The rest are Web Forms types (`System.Web.UI`, expression builders, `SiteMapNode`) and ASMX, which are agent work
    under the existing recipes.
- **Eval:** 0 regressions. The swap changes only what the bar counts.
