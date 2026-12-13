# Corpus

Open-source legacy apps (and synthetic look-alikes) used for evals and public case studies.

- The corpus lives in the separate, public **[`quelvo-corpus`](https://github.com/cadamsmith/quelvo-corpus)** repo
  (imported apps + synthetic apps), created 2026-11-24 and restarted in public on 2026-12-13
  ([ADR 0221](decisions/0221-public-corpus-fresh-repo.md)). Imported apps are copies with their licence file and an
  `UPSTREAM.md` naming the source commit, not GitHub forks (it was private when they were imported). The synthetic
  apps, scripts and workflows are MIT.
- `evals/manifests/` references each app **by commit SHA** (`corpus.json` is the real manifest, `corpus.example.json` shows the format).
- **Check each license before publishing migrated forks.** GPL forks must stay GPL.
- **Check every dependency's licence before importing an app** (ADR 0205): the packages it restores and any binaries
  it commits. The eval restores and compiles against them on every run, so a noncommercial or proprietary dependency
  rules the app out even when the app itself is open source.
- Facts below are from planning (2026-11-24) and partly from memory. Verify framework versions and licenses when forking.

## Invented apps

Two invented .NET Framework 4.8 apps live at the top of `quelvo-corpus`, MIT, next to the imported ones
([ADR 0222](decisions/0222-two-invented-apps.md); five were built on 2026-11-25, [ADR 0011](decisions/0011-webforms-in-milestone-1.md)):

| Folder | App | Shape |
|---|---|---|
| `MarloweFleet/Fleet` | `Marlowe.Fleet.Web` | One MVC 5 project, EF calls and inline role checks in large controllers, ELMAH, six transforms, spreadsheet/PDF/email/file side effects, no tests |
| `MarloweFleet/Platform` | `Tidewater.Platform` | The internal package Fleet depends on: a Framework-only HttpModule that signs on and looks up roles over HTTP during the request, plus static helpers. Consumed from a stand-in private NuGet feed |
| `PinecrestBookings` | `Pinecrest.Bookings.Web` | Static helpers over `HttpContext.Current`, role filter attributes, two JSON serializers, ordered bundles, a small NUnit 2 project |

A Windows workflow in `quelvo-corpus` compiles each one, compiles its pages and views, runs the two web apps on IIS
Express with LocalDB and sends them real requests, and replays both against their migrations. Quelvo's recorder probe
and safety checks run inside Fleet. What that does and does not prove is in `quelvo-corpus/tools/README.md`. The
platform package's request-time behaviour runs only against Quelvo's side-effect stubs.
The same workflow runs the eShopModernizing MVC app the same way, with 22 checks (`quelvo-corpus/eShopModernizing/UPSTREAM.md`).
IIS Express and LocalDB stand in for full IIS and SQL Server until [ADR 0013](decisions/0013-iis-express-localdb-for-legacy-runs.md) says otherwise.

## Candidates

### Highest value: apps with a human-made modern port

The port is ground truth to compare against.

| Legacy | Modern port | Notes |
|---|---|---|
| dasBlog | dasblog-core | |
| SmartStoreNET | Smartstore | In `quelvo-corpus` and the eval at tag `4.2.0` ([ADR 0151](decisions/0151-nuget-gallery-and-smartstorenet-in-the-eval.md)); the port is not imported |
| Umbraco 8 (MVC 5 / .NET Framework) | Umbraco 9+ | In `quelvo-corpus` and the eval at tag `release-8.18.15` ([ADR 0205](decisions/0205-umbraco-and-orchard-replace-the-uc-davis-apps.md)); the port (`release-9.0.0`, same repo) is not imported |
| Orchard 1.x | Orchard Core | In `quelvo-corpus` and the eval at the `1.10.x` head `78ee4efb` ([ADR 0205](decisions/0205-umbraco-and-orchard-replace-the-uc-davis-apps.md)); Orchard Core is a rewrite, so a stress test |
| Git Extensions | (WinForms → modern .NET) | Desktop; later |

### Microsoft samples (credible benchmarks)

- eShopModernizing: Web Forms, MVC and WCF versions of the same app; built for modernization. Checked 2026-11-24:
  MIT, archived upstream, last commit 2023-10. The legacy MVC solution is in `quelvo-corpus` at upstream commit
  `63bc9ec`: MVC 5.2.7 on .NET Framework 4.7.2, old-style csproj with `packages.config`, EF 6.2, Autofac. The same
  solution holds upstream's own partial port (`eShopPorted`: ASP.NET Core 2.2 and EF Core 2.2, still on .NET Framework 4.6.1)
- Contoso University (MVC 5 + EF6)
- Wingtip Toys (Web Forms + Membership)
- MVC Music Store
- NerdDinner
- WCF and CoreWCF samples

### MVC 5 + EF6

nopCommerce 3.x, Roadkill Wiki, MVCForum.

- Bonobo Git Server: in `quelvo-corpus` and the eval at upstream commit `6277ecf` (2021): MVC 5 on 4.6, Windows
  auth, EF6 on SQLite, MSTest ([ADR 0150](decisions/0150-three-public-apps-in-the-eval-audit-off.md)).

### Web Forms

- BlogEngine.NET: in `quelvo-corpus` and the eval at upstream commit `95c8426` (2023): Web Forms with Razor on 4.5,
  MSTest; the planned second deep-tier app ([ADR 0150](decisions/0150-three-public-apps-in-the-eval-audit-off.md)).
- YetAnotherForum.NET: in `quelvo-corpus` and the eval at tag `v2.31.16` (2021): Web Forms at scale on 4.7.2,
  OrmLite, mostly SDK-style projects ([ADR 0150](decisions/0150-three-public-apps-in-the-eval-audit-off.md)).

Not imported: mojoPortal, ScrewTurn Wiki, Gallery Server,
Rock RMS (huge; analysis or a slice only).

### CMS / plugin-heavy

DNN 7–9, Umbraco 7, Composite C1 / C1 CMS, N2CMS (MVC + Web Forms mixed).

### Found by code search ([ADR 0152](decisions/0152-chiro-gap-and-geco-in-the-eval.md))

- Chiro GAP: in `quelvo-corpus` and the eval at upstream commit `95b9d8d` (2017): 54 projects on 4.5, MVC 5 with the
  Web Forms view engine, WCF, database-first EDMX, CAS/AD sign-in, NUnit and MSTest. No longer one of the six
  common-shapes apps, because its back end is WCF hosting; BlogEngine.NET took its place
  ([ADR 0210](decisions/0210-blogengine-replaces-chiro-in-the-common-shapes-six.md)).
- GeCo: in `quelvo-corpus` and the eval at upstream commit `1ec3893` (2026): a regional council's Web Forms app as
  Web Site projects (no `.csproj`).
- UC Davis Purchasing and CRP: in the corpus and the eval from ADR 0153 and ADR 0154, **taken out by ADR 0205**. The apps
  are MIT, but UcdArch, the toolkit both build on, is licensed for noncommercial use by nonprofit educational
  institutions only.
- Considered and dropped: CUAHSI/Azure-Hydroservertools (live credentials in about ten upstream files, and a commercial
  library); Roadkill v2 (its repo commits Mindscape LightSpeed, a commercial ORM, and Oracle's driver; ADR 0205);
  MVCForum (one dependency, Akismet.NET, publishes no licence; ADR 0205).

### Found by scouting ([ADR 0215](decisions/0215-scouting-unseen-apps-tuning-and-holdout.md))

Run 1 (2026-12-12, [ADR 0216](decisions/0216-scouting-run-1-opserver-and-carrotcake.md), #306):

- Opserver: in `quelvo-corpus` at upstream commit `9fa9c21` (2017), the first **tuning** app (`evals/manifests/scouting.json`).
- CarrotCakeCMS-MVC: in `quelvo-corpus` at upstream commit `bfc5c38` (2026), the first **holdout** app
  (`evals/manifests/holdout.json`).
- Vetted, not imported: CarrotCakeCMS (Web Forms; the same author and much of the same code as CarrotCakeCMS-MVC).
- Not imported, stopped in vetting: dasBlog (untraced and commercial binaries), Hotcakes Commerce (a committed DNN
  install and databases), FlexDotnetCMS (a committed database and key), DFID Aid Management Platform (an untraced
  referenced binary), Sheng.WeixinConstruction (a hard-coded app secret in code), ZKEACMS (MVC 4).
- Not imported, dropped before download: Fr8Core (proprietary), n2cms (LGPL-2.1), C1 CMS (MPL-1.1), nopCommerce (NPL),
  ATSPM (hosts WCF services), Kooboo CMS (MVC 4), SocialGoal (a 2014 sample), MrCMS, RaccoonBlog and GitCandy (no
  pre-ASP.NET Core `packages.config` commit found).

Run 2 (2026-12-12, [ADR 0218](decisions/0218-scouting-run-2-modernworkplaceconcierge-and-joinrpg.md), #306):

- ModernWorkplaceConcierge: in `quelvo-corpus` at upstream commit `ef036f4` (2022), the second **tuning** app
  (`evals/manifests/scouting.json`). MVC 5 with SignalR 2 and OWIN OpenID Connect.
- joinrpg-net: in `quelvo-corpus` at upstream commit `c18b0c4` (2019), the second **holdout** app
  (`evals/manifests/holdout.json`).
- Vetted, not imported: ControleEstoque (MVC 5 + EF6; may follow a video course), Gallery Server (Web Forms user
  controls, Web API 2 and SignalR on SQL CE; XL).
- Not imported, stopped in vetting: HomeShow, GreenHospital and ApplicantTracking (under 3,000 C# lines), mvcforum (no
  licence file at its last `packages.config` commit), roadkill (commercial referenced binaries), BiblePay foundation
  (commercial and untraced referenced binaries), HappyMe (a hard-coded app secret), Analytics (a real-looking API key
  in code), MIMS (a non-profit-only bundled library), stock-exchange-investor (a noncommercial bundled library),
  Balkan Air (personal data in code; a course project).
- Not imported, dropped before download: Wilson (ASP.NET Core), IBN (.NET 3.5 with no NuGet), Sanalog and
  BookShop-YiShuGuan (Web Site projects with no `.csproj`), mojoPortal (no licence), Kudu (archived; a service).
  DNN Platform and ONLYOFFICE CommunityServer were looked up but not pinned: left for a later run.

### Real production code

- NuGet Gallery: in `quelvo-corpus` as a wide-tier app at upstream commit `14e370a` (2020-11-04), the gallery solution
  only: 18 old-style projects on .NET Framework 4.7.2, MVC 5, EF6 code-first, OWIN, real tests. Apache-2.0.
  Current `main` is mostly SDK-style ([ADR 0025](decisions/0025-wide-tier-corpus-check.md)). In the eval since
  [ADR 0151](decisions/0151-nuget-gallery-and-smartstorenet-in-the-eval.md)
- Kudu (Web API, heavy IIS, archived)

### Desktop (out of scope for now)

KeePass, Open Live Writer, Greenshot.

## Recommendations

- **First eval set:** eShopModernizing (MVC) + dasBlog + SmartStoreNET + Umbraco 8, then eShopModernizing Web Forms/WCF.
- **Public case studies:** eShopModernizing (MVC), SmartStoreNET, then one Web Forms/WCF showcase.
- **First hand migration (M1):** eShopModernizing (MVC) to .NET 10, logging every problem → recipes.

## Studying real-world legacy shapes

Real-world legacy apps that can't be published can still be studied for their shape. Profiling them
is tracked in issue #12. Rules:

- **Use them only for aggregate structural analysis:** architecture, stack, patterns, auth, DB setup, frontend
  tooling, testing, CI/CD.
- **Never** copy code. **Never** use them for training. **Never** migrate them. **Never** commit them anywhere.
- Redact all secrets and personal data.
- Confirm the owner has the right to keep and analyze them **before** doing so.
- The output feeds the design of **synthetic look-alike apps** (which go in `quelvo-corpus`).

**Where it happens:** `local-analysis/` at the repo root. It is git-ignored, so the apps, the per-app
reports and the JSON summaries stay on the owner's machine. Only aggregate conclusions (shapes, no names, no code)
are written into issues or docs.

Method: one fresh Claude session per codebase with the prompt in
[corpus/codebase-analysis-prompt.md](corpus/codebase-analysis-prompt.md); save each JSON summary; aggregate the
summaries in a final session; decide which synthetic apps to build.

The same rules apply to any external proprietary codebase. Client code is a separate matter: it lives only in
that client's private engagement repo ([ADR 0001](decisions/0001-monorepo-plus-corpus.md)).
