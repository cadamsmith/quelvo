# 0141. `quelvo scan`'s effort estimate is a relative size band, not hours

## Context

Milestone 2 (#3) asks for a "rough effort estimate" from the scan. No engagement has logged hours yet, so there is
nothing to turn findings into hours or days. CLAUDE.md forbids invented numbers, ADR 0050 and 0051 exclude times from
agent sessions, and ADR 0056 keeps any effort figure off the site until an estimator has real runs behind it. The owner
chose a size band with no hours (2026-12-09).

## Decision

Every scan carries an `effort` estimate: points per project, their sum for the scan, and a band on one scale.

- **Finding points:** severity weight × count factor. Weights are High 8, Medium 3, Low 1, Info 0. The count factor is
  1 + floor(log2(count)): one use counts 1, two or three count 2, four to seven count 3, and 139 server controls count 8.
- **Size points:** round(2 × log2(1 + source lines / 1,000)): 1,000 lines give 2 points, 10,000 give 7, and 85,000 give 13.
  A project with no size (VB.NET) gets 0. The size term is a log on purpose: on a linear scale, NuGet Gallery's
  85,000-line test project outranked everything but its web project.
- **Bands** (one scale for a project and for a whole scan): below 30 is S, below 60 M, below 160 L, and 160 or more XL.
- **What it says about itself:** the JSON and the text output carry the same note: "Relative size against Quelvo's
  reference apps, uncalibrated: not hours, not days, not a price tier." The band letters are not app price tiers.

Every weight, the count factor, the size term and the thresholds are **assumptions**. Their only evidence is the
corpus run below. They are recalibrated from logged engagement hours once those exist (#7, #114).

The thresholds were set by scanning each corpus app on its own (quelvo-corpus 67e2822, 2026-12-09):

| Scan root | Points | Band | Largest project |
| --- | --- | --- | --- |
| `NuGetGallery` | 275 | XL | `NuGetGallery.csproj` 166 (XL) |
| `synthetic/webforms-app` | 91 | L | `Larkspur.Helpdesk.Web.csproj` 91 (L) |
| `eShopModernizing/eShopLegacyMVCSolution` | 86 | L | `eShopLegacyMVC.csproj` 57 (M) |
| `eShopModernizing/eShopLegacyWebFormsSolution` | 66 | L | `eShopLegacyWebForms.csproj` 66 (L) |
| `synthetic/template-family/assets` | 53 | M | `Fenwick.Assets.Web.csproj` 46 (M) |
| `synthetic/static-context-app` | 49 | M | `Pinecrest.Bookings.Web.csproj` 48 (M) |
| `synthetic/template-family/permits` | 42 | M | `Fenwick.Permits.Web.csproj` 42 (M) |
| `synthetic/template-family/training` | 41 | M | `Fenwick.Training.Web.csproj` 41 (M) |
| `synthetic/template-family/visitors` | 41 | M | `Fenwick.Visitors.Web.csproj` 41 (M) |
| `synthetic/fat-controller-app` | 39 | M | `Marlowe.Fleet.Web.csproj` 39 (M) |
| `synthetic/read-only-api` | 29 | S | `Harborline.Rates.Api.csproj` 29 (S) |
| `synthetic/platform-module` | 18 | S | `Tidewater.Platform.csproj` 18 (S) |
| `eShopModernizing/eShopMigratedMVC` (check) | 9 | S | `eShopLegacyMVC.csproj` 6 (S) |
| `eShopModernizing/eShopMigratedWebForms` (check) | 6 | S | `eShopLegacyWebForms.csproj` 6 (S) |

The two already-migrated eShop apps are a check, not calibration points: they must come out S, and they do.

## Consequences

- Findings do not change. The corpus scans give the same findings as on main (31, 34 and 94).
- The eShop MVC solution (86) outscores eShop Web Forms (66) only because its folder also holds `eShopPorted` and a
  utilities library. Per project, Web Forms is higher (66 against 57). The count factor damps page counts too: a Web
  Forms rewrite may be underweighted. Logged hours will show it.
- The estimate stays off the site and out of `docs/blocker-scan/rules.json` (ADR 0056).
- The band is not a quote input. ADR 0051 is superseded in part: effort and price stay the engineer's judgment until
  logged hours calibrate the band. The assessment playbook says so.
- ADR 0056 and `docs/site.md` now say the band stays off the site because it is uncalibrated.
- Older scan files load with no estimate (`effort` is null).
- The checklist line stays open for UNC paths.

## Date

2026-12-09
