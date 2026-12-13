# 0155: Drop a package with no modern .NET build when nothing in the project uses it

Date: 2026-12-10

## Context

ADR 0154 added UC Davis CRP to the eval. It stopped at restore with NU1202: `recaptcha` 1.0.5 ships only `net20` and
`net40` builds, so NuGet refuses it for `net10.0`. CRP no longer uses it. Its captcha filter and `GenerateCaptcha`
helper are commented out, and the package stays in `packages.config` by habit. One unused reference stopped the whole
migration before a single compile error could be counted.

ADR 0154 left open how to treat such a package. The owner agreed to drop it when nothing uses it.

`package-map` can't decide this: it sees one `.csproj` at a time, and whether a package is used is in the project's
code. Its drops are packages that ASP.NET Core or .NET 10 already provide, which are safe without looking at the code.

## Decision

- **A new project codemod, `unused-package-drop`,** runs right after `package-map`. It removes a
  `<PackageReference>` to a known framework-only package when no code in the project uses it, and leaves a note
  naming the package and version.
- **The list of packages is curated, one entry per real run.** Each entry names the package id and the namespaces its
  code would use. The first is `recaptcha` (namespace `Recaptcha`, ADR 0154). A general rule ("any package restore
  refuses") would need the package's assemblies to know its namespaces. That would be I/O in a codemod, and an
  assembly name is not a namespace.
- **What counts as a use:**
  - in C#, the namespace's first segment as an identifier, found with Roslyn, so comments, strings and inactive
    `#if` blocks don't count;
  - a `<Using>` item in the project;
  - the namespace as a whole word outside a comment in a view, page, handler or config file. This runs before
    `views-webconfig-to-viewimports`, so a view folder's `Web.config` `<namespaces>` still count.
- **A package that is used is left alone.** Restore still fails on it, which is the right result: its code needs a
  replacement, and that is a judgment call, not a mechanical change.

## Consequences

- **`ucd-crp` gets past restore.** Against the ADR 0154 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.
  The baseline is regenerated. The three NU1202 errors are gone. Restore's next errors, NU1605 package downgrades in
  `CRP.Core` (`Serilog`, `Microsoft.Extensions.Primitives`), are fixed by the build → fix loop's existing fixer
  (ADR 0146). The build now stops at 4 distinct compile errors, all in `CRP.Core/Abstractions/IChartProvider.cs`:
  it uses `System.Web.UI.DataVisualization.Charting` (Web Forms charting), which has no ASP.NET Core version. That
  needs a replacement chosen by a person, not a codemod.
- Adding the next package is one line in `UnusedPackageDropCodemod.DefaultPackages`, with the run that found it.
- The check is conservative. Code that mentions the namespace in a way that is not really a use (a class of the
  app's own named `Recaptcha`, a C# comment inside a Razor code block) keeps the package, and restore fails as before.
