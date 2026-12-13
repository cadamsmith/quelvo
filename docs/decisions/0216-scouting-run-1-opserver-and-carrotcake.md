# 0216: Scouting run 1 imports Opserver as the first tuning app and CarrotCakeCMS-MVC as the first holdout

## Context

ADR 0215 set up scouting: find unseen apps, vet them, scan them, ask the owner which to import, and alternate imports
between tuning and holdout apps. This is the first run (#306, comment of 2026-12-12).

- **Find:** code and repo search gave 629 repos. 57 passed stars ≥ 5, an open licence, not a fork, and a push after
  2016; 8 of those were real apps. 11 more came from lookups by name, including `docs/corpus.md` candidates: 19
  candidates.
- **Dropped before download (10):** licence not on the list (Fr8Core proprietary, n2cms LGPL-2.1, C1 CMS MPL-1.1,
  nopCommerce's NPL), WCF hosting (ATSPM), MVC 4 (Kooboo), a 2014 sample (SocialGoal), and three apps on ASP.NET Core
  with no `packages.config` commit found (MrCMS, RaccoonBlog, GitCandy).
- **Stopped in vetting (6 of 9):** dasBlog (untraced and commercial binaries, VB.NET), Hotcakes (a full DNN install of
  binaries, committed databases), FlexDotnetCMS (a committed database and a real-looking key), DFID AMP (an untraced
  referenced binary), Sheng.WeixinConstruction (a hard-coded WeChat AppSecret and phone numbers in files the build
  needs), ZKEACMS (MVC 4).
- **Vetted (3):** Opserver (MIT), CarrotCakeCMS-MVC and its Web Forms sibling CarrotCakeCMS (both MIT, same author).

Two assumptions were made while vetting:

- **LGPL and MPL count as "not on the list".** The skill lists MIT, Apache-2.0, BSD, MS-PL, MS-RL, GPL and AGPL.
  LGPL-2.1 (n2cms) and MPL-1.1 (C1) were not admitted quietly. The owner can widen the list.
- **A committed `packages/` folder is not taken.** It is restored package content, not the app, and Opserver's
  includes `Microsoft.Net.Compilers` 2.1.0, whose licence does not allow redistribution. The eval restores the packages
  from nuget.org, as it does for eShopModernizing and Bonobo, which also use that package.

## Decision

- **Decided by the owner:** import Opserver first and CarrotCakeCMS-MVC second. By ADR 0215's alternation, Opserver
  is the first **tuning** app and CarrotCakeCMS-MVC the first **holdout**. The Web Forms CarrotCakeCMS is not taken,
  because the two share an author and much of their code.
- quelvo-corpus `cdd8e27e` adds `Opserver/` (upstream `9fa9c21d`, 2017-08-19: the last commit before its move to
  `PackageReference`) and `CarrotCakeCMS-MVC/` (upstream `bfc5c38e`, 2026-09-29). Every file was checked against
  upstream's blob hash. Left out: Opserver's `packages/`, and both apps' `.gitattributes` and `.gitignore` files.
- New manifests in `corpus.json`'s format, with `commonShapes: false`: `evals/manifests/scouting.json` (entry
  `opserver`) and `evals/manifests/holdout.json` (entry `carrotcake-cms-mvc`). Neither app has tests, so both expect
  `builds` only.
- The stopped and dropped candidates go into `docs/corpus.md`'s "not imported" lists, so later runs skip them.

## Consequences

- **Holdout, totals only:** `carrotcake-cms-mvc` doesn't build: 627 build errors, plus 5,284 hidden. This is the
  starting point that later runs compare against.
- **Tuning, `opserver`:** it doesn't build: 16 build errors, plus 485 hidden, in 153 causes.
  - **It shares 47 of the bar's 211 causes (116 errors).** The largest shared ones are `WebViewPage` (34),
    `OutputCacheAttribute` (18), `HttpVerbs` (7) and `HttpRequest.ServerVariables` (4). This is evidence the bar's
    causes are common beyond the six.
  - **84 causes (278 errors) are new to the eval.** Proposed issues filed for the largest:
    - #310, Razor helpers that `razor-helper-local-function` leaves alone (the `App_Code` ones and those that
      `return`): 26 causes, 166 errors, plus 26 in the shared `helper` cause.
    - #311, WMI and the `System.Management` package: 9 causes, 29 errors.
    - #312, `IHtmlString` and `IHtmlContent` still mixed: 3 causes, 24 errors.
- The bar and `evals/baselines/corpus.json` don't change: neither app is in `corpus.json`.
- The next import (the third) is a tuning app.

## Date

2026-12-12
