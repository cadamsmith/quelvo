# 0199: The eval compiles the projects behind a failed one, to measure what is left

Date: 2026-12-12

## Context

The owner chose to measure before setting the bar for "Cover the common shapes" (#3, 2026-12-12). The eval's error
counts were a lower bound: MSBuild skips a project whose reference failed, so NuGet Gallery's 14 errors came from 4 of
its 18 projects, and nothing behind `NuGetGallery.Core` was ever compiled. `csc` also stops before method bodies when a
project has declaration errors. No `dotnet build` setting gets past either: `csc` emits no assembly when it has errors.

## Decision

- **After a failed build, the eval compiles the rest with Roslyn** (`RoslynHiddenErrorCompiler`, in `Quelvo.Evals`). It
  loads each solution in `MSBuildWorkspace`, where a project reference is the referenced project's compilation, errors
  and all. It compiles every project behind a failed one, and the failed ones too. Source generators run; analyzers
  don't. It loads with the eval's build settings (`NuGetAudit=false`, `WarningsNotAsErrors=NU1701`).
- **A separate field, `RunResult.Hidden`.** It holds the errors in projects behind a failed one, plus the errors in the
  failed projects' method bodies that `csc` skipped. They are stored grouped by code and message, each group with its
  count and how many are in test projects, so the baseline stays small (1.4 MB; one line per error made it 18 MB).
  `BuildErrors`, `Built`, the stage and regression checks are unchanged: the hidden errors are a measurement and never
  decide whether an entry built. If the measurement throws, the run goes on and records the failure. `quelvo eval`
  prints the hidden errors per entry, and prints the failure groups both ways.
- **An agreement check on every run.** For the failed projects, the run compares the compiler's C# errors with
  `dotnet build`'s and prints how many match.
- **What isn't counted:**
  - A project still on .NET Framework, which has no reference assemblies on this machine (CS0518). It is listed as not
    compiled. Counting it would make every type an error.
  - A project the workspace couldn't load. The workspace reports MSBuild's restore warnings (NU1701, NU1603, NU1510) as
    "failures", so a project counts as not loaded only when its solution lists it and the workspace has no project for it.
- **`Microsoft.Build.Locator` and the unused `MsBuildBootstrap` stub are removed.** The workspace loads projects in its own
  build host process. Locator's build check blocked every project that referenced the workspace package, and nothing
  called the stub.

## Consequences

- First full run (19 entries, about 2.5 minutes, 0 regressions against the baseline):
  - The compiler matched every C# error `dotnet build` reported in the failed projects of each entry, and found no
    project it couldn't load. Chiro GAP has 8 .NET Framework projects it didn't compile.
  - 45,127 errors in all. In scope for "Cover the common shapes" (the real MVC, Web API and library apps: NuGet
    Gallery, Bonobo, SmartStoreNET, Chiro GAP, UCD Purchasing, UCD CRP), there are 37,630: 18,777 in app and library
    projects and 18,853 in test projects. They fall into 1,820 groups (same code and message).
  - **By root cause** (the missing type, namespace or member the message names), there are 1,341 causes. 177 appear in
    2 or more of the six apps and cover 10,061 errors (1,432 of them in tests). 68 appear in 3 or more and cover 6,309.
    40 appear in 4 or more and cover 5,358.
  - The System.Web base types (`HttpContextBase`, `HttpRequestBase`, `HttpResponseBase`, `HttpContextWrapper`,
    `HttpSessionStateBase`, `HttpServerUtilityBase`) appear in all six apps:
    - 615 errors in source code, which either option for libraries can fix (#3, 2026-12-12);
    - 287 CS7069 errors from precompiled packages that reference `System.Web`. Microsoft's adapters package
      (2.3.0) ships no `System.Web` assembly, so neither option fixes these: they need replacement packages.
- **Raw counts are dominated by single causes.** 17,784 of UCD Purchasing's 18,597 hidden errors are in its test project,
  and 9,700 of them are `The name 'Assert' does not exist`: MSTest v1, which no codemod migrates yet. Comparisons and the
  bar for #3 should count root causes and the entries they reach, not occurrences. A test project is one with a test
  framework package, `IsTestProject`, or a name like `App.Tests` or `App.Facts` (MSTest v1 has neither of the first two).
- Fixing one layer can still reveal more: a type that resolves exposes its members. The hidden count is a better lower
  bound, not the final number.
- The baseline is regenerated with the new field. The dashboard doesn't show it yet.
