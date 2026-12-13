# 0218: Scouting run 2 imports ModernWorkplaceConcierge as the second tuning app and joinrpg-net as the second holdout

## Context

This is the second scouting run under ADR 0215 (#306, comment of 2026-12-12). It is the first run to use ADR 0217's
scripts.

- **Find:** code and repo searches found 1,648 repos, and 216 passed the filter. Of those, 16 went forward, and 3
  more were added by name (mvcforum, roadkill, GalleryServer): 19 candidates.
- **Dropped before download (4):**
  - Wilson: ASP.NET Core.
  - IBN: .NET 3.5 with no NuGet, plus desktop clients.
  - Sanalog and BookShop-YiShuGuan: Web Site projects with no `.csproj`.
- **Not pinned:**
  - DNN Platform and ONLYOFFICE CommunityServer were looked up by name but not pinned. Both are very large; they are
    left for a later run.
  - mojoPortal has no licence, and Kudu is an archived service.
- **Stopped in vetting (11 of 15):**
  - HomeShow, GreenHospital and ApplicantTracking: under 3,000 C# lines.
  - mvcforum: no licence file at its last `packages.config` commit.
  - roadkill: commercial referenced binaries.
  - BiblePay foundation: commercial and untraced referenced binaries.
  - HappyMe: a hard-coded app secret.
  - Analytics: a real-looking API key in a compiled file, commented out.
  - MIMS: a non-profit-only bundled client library.
  - stock-exchange-investor: a noncommercial bundled client library.
  - Balkan Air: personal data in code, and a course project.
- **Vetted (4):**
  - ModernWorkplaceConcierge (MIT): MVC 5 + Web API 2 + SignalR 2, 1 project.
  - joinrpg-net (MIT): MVC 5 + Web API 2 + EF6, 35 projects, xUnit tests.
  - ControleEstoque (MIT): MVC 5 + EF6, 2 projects.
  - GalleryServer (GPL-3.0): Web Forms user controls + Web API 2 + SignalR on SQL CE, XL.

Four judgments were made while vetting:

- **Bundled client libraries count as packages.** MIMS commits jQuery EasyUI under a freeware licence for non-profit
  use only. stock-exchange-investor commits Highcharts, which has a noncommercial licence. ADR 0205 stops a candidate
  for a noncommercial NuGet package, so the same rule applies to a library committed under `Content/` or
  `bower_components/`.
- **An author's personal email address in compiled code counts as personal data** and stops a candidate. Balkan Air
  hard-codes one in its mail sender, beside a placeholder password. Being a course project weighed in the same
  direction.
- **An Application Insights instrumentation key is kept.** Both imports carry one in their shared layout, and
  ModernWorkplaceConcierge also has one in `ApplicationInsights.config`. The layout sends the key to every visitor's
  browser, and Microsoft documents it as an identifier, not a secret. Each `UPSTREAM.md` names it. `vet.py` missed
  these keys, so it now has an `instrumentation-key` lead.
- **joinrpg-net's README disagreed with its licence file.** At the pin, the README said "Apache 2.0" and `LICENSE.MD`
  said MIT. Upstream's head keeps the MIT file and has dropped the README line. Both licences are on the list and
  neither adds terms, so the app was admitted as MIT.

`vet.py`'s email lead regex went quadratic on long runs with no `@`: on roadkill's 1.3 MB SQL test dump, it ran for more
than ten minutes. It is now anchored and bounded, and the whole run vets in 12 seconds.

## Decision

- **Decided by the owner:** import ModernWorkplaceConcierge first and joinrpg-net second. These are imports #3 and #4,
  so by ADR 0215's alternation ModernWorkplaceConcierge is a **tuning** app and joinrpg-net a **holdout**.
  ControleEstoque and GalleryServer are vetted but not taken.
- quelvo-corpus branch commit `f9466f77`, merged as `885730a7`, adds two folders:
  - `ModernWorkplaceConcierge/`: upstream `ef036f4a`, the 2022 head.
  - `joinrpg-net/`: upstream `c18b0c43` (2019-02-01), the last commit before its move to `PackageReference`.

  Every file was checked against upstream's blob hash. Only `.gitattributes` and `.gitignore` were left out.
- New entries, with `commonShapes: false`:
  - `modern-workplace-concierge` in `evals/manifests/scouting.json`. It has no tests, so it expects `builds` only.
  - `joinrpg-net` in `evals/manifests/holdout.json`. It has xUnit tests, so it also expects `testsPass`.
- Every decided candidate goes into `seen.txt` and `docs/corpus.md`.

## Consequences

- **Holdout, totals only:** `joinrpg-net` doesn't build: 15 build errors, plus 743 hidden.
- **Tuning, `modern-workplace-concierge`:** it doesn't build: 18 build errors, plus 62 hidden, in 43 causes.
  - **It shares 23 of the bar's 211 causes (45 errors),** mostly `HttpContext`, bundling and routing. 8 more causes (10
    errors) appear in other entries but are under the bar.
  - **12 causes (25 errors) are new to the eval.** Proposed issues are filed for the two largest clusters:
    - #316: a stray `using Microsoft.Ajax.Utilities` whose `ForEach` extension is lost. 8 causes, 11 errors.
    - #317: `ConfigurationManager` reads in static readonly fields stay unrewritten. 1 cause, 10 errors.
  - The rest are single errors: `EnumHelper` (2), an `OnActionExecuting` override's access modifier (1), and
    `KeyValuePair` made ambiguous by Microsoft Graph (1).
  - So far, SignalR shows up only in the run's list of .NET Framework-only packages, not as a cause.
- The bar and `evals/baselines/corpus.json` don't change: neither app is in `corpus.json`.
- The next import (the fifth) is a tuning app.

## Date

2026-12-12
