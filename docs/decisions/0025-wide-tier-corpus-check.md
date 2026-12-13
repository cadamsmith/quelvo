# 0025: A wide tier of public apps checked by scan and codemod idempotency, starting with NuGet Gallery 2020

Date: 2026-11-26

## Context

Every codemod so far comes from the eShopModernizing hand migration. eShop is a modernization demo, so it is small,
tidy and code-first, while real line-of-business apps commonly use database-first EDMX. Issue #49 proposed a wide tier: many
public apps that are never built or run, used only for deterministic checks. The owner put a thin slice of it in
milestone 1 (#2): import NuGet Gallery into `quelvo-corpus`, then run `quelvo scan` and each codemod's idempotency
against it. Compile checks were left out, and so were the other candidate apps.

Today's NuGet Gallery `main` is no longer legacy-shaped. In it, only 2 of about 100 projects are old-style csproj, and
the repo has taken in the NuGet.Jobs solutions (146 projects). Its libraries moved to SDK-style from November 2020
(`NuGetGallery.Core`, upstream #8320) to May 2022.

## Decision

- **Snapshot:** upstream commit `14e370ad90860be6e19c8daf8094eef9ba03d078` (2020-11-04), the last merge to `main`
  before the first SDK-style conversion. At that commit all 25 csproj are old-style and every project targets .NET
  Framework 4.7.2. Upstream's later conversions can then be compared with ours, as a partial human port.
- **Copy:** the 18 projects in `NuGetGallery.sln`, plus the root files they need and the licence, copyright and
  credits files. Unmodified, and checked blob by blob against upstream (`quelvo-corpus/NuGetGallery/UPSTREAM.md`).
- **The check** (`evals/Quelvo.Evals/WideTierCheck.cs`, run by `evals/Quelvo.Evals.WideTier`):
  - reads the app into memory once, so the imported tree is never written to;
  - runs `quelvo scan` and reports the findings by rule, without scoring them;
  - runs each codemod **alone** on the original tree, then all of them **chained** in pipeline order
    (`sdk-style-conversion`, `package-map`, `tfm-bump`, `mvc-api-moves`, `non-controller`,
    `actionlink-named-arguments`). Chaining matters because some codemods accept only SDK-style projects, which
    exist only after the first step. On NuGet Gallery, `tfm-bump` changes 0 projects alone and 18 chained;
  - after every step, applies the codemod to its own output. Any further change is a failure, and so is an exception.
    Both fail the run (exit 1);
  - reports, for each codemod, how many files or projects it accepted and changed, so a codemod that changed nothing
    is visible, not a silent pass.
- **Where it runs:** a Linux job in `quelvo-corpus` CI, pinned to a `quelvo` commit like the recorder jobs. No Windows,
  IIS or database. A test in `tests/Quelvo.Evals.Tests` requires every codemod class to be in the pipeline.
- No `quelvo` CLI command for this. `quelvo eval` is a separate M1 item.

## Consequences

- The check proves only that codemods do not crash and are fixed points on real code. It does not prove the
  result compiles or behaves the same. That is the deep tier's job (eShop now, BlogEngine.NET in M2, #3).
- A new wide-tier app costs a folder in `quelvo-corpus` and an entry in the CI job. The rest of #49's candidates are
  not scheduled.
- The 2020 snapshot will not change. It is meant to be legacy-shaped, not current.
- NuGet Gallery is code-first EF6. The check still has no real database-first EDMX app (#49).
