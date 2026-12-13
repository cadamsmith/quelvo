# 0151: NuGet Gallery and SmartStoreNET join the eval

Date: 2026-12-09

## Context

ADR 0150 added three public apps to the eval and turned NuGet's audit off for eval builds. That audit was the only
stated reason NuGet Gallery stayed out of the eval (ADR 0146), although it has been in `quelvo-corpus` since ADR 0025.
#3's "second eval set" line asks for apps that have a human-made modern port, to serve as ground truth. Until now the
corpus had none. On 2026-12-09 the owner chose NuGet Gallery and SmartStoreNET as the next two.

## Decision

- **NuGet Gallery joins the eval manifest** at corpus `bfda500`. It needs no new import. It expects `builds` and
  `testsPass` (it has 7 xUnit projects), but not `replayClean`.
- **SmartStoreNET `4.2.0` is imported unmodified into `quelvo-corpus`** (commit `7e9aaa7`). It goes into the `Wide tier`
  workflow and the eval manifest (`SmartStoreNET/src`, with `SmartStoreNET/lib` as a support path). It expects `builds`
  and `testsPass` (5 NUnit 2.6 projects), but not `replayClean`. `SmartStoreNET/UPSTREAM.md` records what was taken,
  the shape and the secret sweep.
  - **Licence:** GPL-3.0. Its human port, `smartstore/Smartstore`, is AGPL-3.0 and is not imported. Comparing
    against it is future work.
  - **`SmartStore.Licensing.dll` is left out.** It is a closed binary with no source and no licence stated in the
    repo, so under the hard rule on external proprietary code it does not go in the corpus. The one project that
    references it, `SmartStore.Admin`, has an unresolved reference.

## Consequences

- **15 entries, 6 of them real apps.** Against the ADR 0150 baseline (SDK 10.0.405): 0 regressions, 0 better, 2 new.

  | Entry | Distinct errors | Largest groups |
  | --- | --- | --- |
  | `nuget-gallery` | 63 | NU1701 ×58, NU1603 ×5 (restore stops before compiling) |
  | `smartstore-net` | 239 | CS0246 ×105, CS0234 ×79, CS1069 ×51 |

  NuGet Gallery's restore errors drop from 73 (ADR 0149) to 63. The ten NU190x vulnerability errors no longer appear
  because the eval builds with the audit off (ADR 0150).
- **Failure groups now span more entries.** `System.Web.UI` and `HttpApplication` appear in 3 entries. `HttpContextBase`,
  `System.Web.Hosting`, `AllowHtml`, `MemoryCache` (`System.Runtime.Caching`), `AuthorizationContext` and
  `System.Web.Configuration` appear in 2 each. These are candidates for the next codemods.
- **The second-eval-set line in #3 is partly done.** SmartStoreNET is in; Umbraco 8 is not. dasBlog's legacy source was
  not found (#49).
- **The eval takes longer.** SmartStoreNET builds two solutions (`SmartStoreNET.sln` and `SmartStoreNET.Minimal.sln`).
