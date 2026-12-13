# 0167: The eval keeps NU1701 a warning, and a build fixer raises a missing pinned version

Date: 2026-12-10

## Context

NuGet Gallery stopped at restore with 63 errors. 58 were NU1701: a package with no build for the project's target,
restored from its .NET Framework build. NuGet Gallery sets `TreatWarningsAsErrors`, so each one stopped the build. The
packages are OWIN auth, Azure SDK v1, WebActivator, ELMAH, and NuGet's own `NuGet.Services.*` libraries. The other 5
were NU1603: `NuGet.Services.*` 2.74.0 pinned, not on the feed, and 2.81.0 resolved instead.

ADR 0146 forbids the build → fix loop's fixers from changing an app's warning settings, so NU1701 can't be fixed
there. For a customer, NU1701 is a real finding: a package that may not work on .NET 10. For the eval, it hides every
compile error behind restore. That is the same situation as NuGet's audit, which ADR 0150 turned off for the eval
only. The owner chose the same treatment in a round of questions.

## Decision

- **`DotnetBuilder` takes `frameworkPackagesAsErrors`.** When it's false, the builder passes
  `-p:WarningsNotAsErrors=NU1701` to restore, build and pack. `quelvo eval` sets it false. `quelvo migrate --build`
  keeps the app's setting, so a customer still sees NU1701 as the app makes it.
  - The global property replaces an app's own `WarningsNotAsErrors` list. No corpus app sets one (checked
    2026-12-10). An app that did would see those warnings become errors in the eval, and the baseline would show it.
  - `NoWarn` would hide NU1701 entirely. `WarningsNotAsErrors` keeps it in the output as a warning.
- **A new build fixer, `missing-version`,** runs after `package-downgrade`. For NU1603 ("X 1.0 was not found. X 1.2
  was resolved instead"), it raises every `PackageReference` that pins X at exactly 1.0 to 1.2, the version the build
  already uses. A pin written another way, or more than one resolved version, is left for a person.

## Consequences

- **Eval against the ADR 0166 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  `nuget-gallery` gets past restore for the first time: its 63 restore errors are gone, and it shows 17 compile
  errors (CS0246 ×16, CS0234 ×1).
- The 58 packages are still restored from their .NET Framework builds. Whether each one works on .NET 10 is for the
  compile errors, and later the tests and replay, to show.
