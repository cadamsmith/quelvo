# Packages and restore errors after the TFM bump

## Detect

- Restore errors after `package-map` and `tfm-bump`: NU1202 (no `net10.0` build), NU1605 (downgrade), NU1510
  (the framework provides the package), NU1603 (pinned version not found), NU1701 (restored for .NET Framework).
- Compile errors CS1069 (type forwarded to an assembly the project lacks) and CS0234/CS0246 for namespaces that were in
  the .NET Framework but are packages now (`System.Runtime.Caching`, `System.DirectoryServices`).
- NUnit 2.x test projects; libraries that name `IConfiguration` without the shared framework.

## Steps

1. `package-map` swaps, raises and drops packages per its map. NUnit goes to 3.14.0, with `Microsoft.NET.Test.Sdk`
   17.14.1 and `NUnit3TestAdapter` 5.0.0 added beside it
   ([ADR 0148](../docs/decisions/0148-nunit-2-raised-to-3-with-test-sdk.md)).
2. `unused-package-drop` removes a known framework-only package that no code, `<Using>`, view or config file uses,
   with a note ([ADR 0155](../docs/decisions/0155-drop-unused-framework-only-packages.md)). A used one is left: it
   needs a replacement, chosen by a person.
3. `namespace-packages` adds the package for a namespace the code uses (`System.Runtime.Caching`,
   `System.DirectoryServices`, `System.DirectoryServices.AccountManagement`;
   [ADR 0159](../docs/decisions/0159-shared-failures-caching-allowhtml-web-configuration.md),
   [ADR 0161](../docs/decisions/0161-directory-services-packages-and-mvc-html-helpers.md)).
   `configuration-package` adds `Microsoft.Extensions.Configuration.Abstractions` to a library that names
   `IConfiguration` ([ADR 0156](../docs/decisions/0156-configuration-package-for-libraries.md)).
4. Build with `quelvo migrate --build`. The build → fix loop's fixers do what NuGet and the compiler ask
   ([ADR 0146](../docs/decisions/0146-build-fix-loop-deterministic-fixers-first.md)):
   - `package-downgrade` (NU1605) raises pins at exactly the low version;
   - `framework-provided-package` (NU1510) removes the reference;
   - `missing-version` (NU1603) raises an exact pin to the version restore resolved
     ([ADR 0167](../docs/decisions/0167-eval-nu1701-as-warning-and-missing-version-fixer.md));
   - `forwarded-type-package` (CS1069) adds the listed package named in the message, such as `System.CodeDom`,
     `System.Drawing.Common` or `System.Data.SqlClient` 4.9.1
     ([ADR 0157](../docs/decisions/0157-forwarded-type-package-fixer.md)).
5. Runtime packages the codemods and fixers add are pinned together at 10.0.16
   ([ADR 0169](../docs/decisions/0169-runtime-package-pins-10-0-16.md)). Keep any you add by hand on the same patch.
6. What is left (a used framework-only package, a forwarded assembly not on the list, `System.Web`) needs a person:
   find the replacement package or rewrite the code. For an MVC 5 add-on that `package-map` dropped (ADR 0204), rewrite its
   uses with ASP.NET Core's own helpers or tag helpers, not a look-alike package. `MvcCheckBoxList`'s
   `CheckBoxListFor(..., Position)` is already shimmed by `mvc-checkbox-list-shim` (ADR 0211); its other overloads
   need a loop of `<input type="checkbox">` with the property's name.

## Gotchas

- Warnings are never silenced. The loop refuses a change to `NoWarn`, `WarningsAsErrors`, `WarningsNotAsErrors`,
  `TreatWarningsAsErrors` or `NuGetAudit`. NU1701 means a .NET Framework build was restored: it may compile and fail
  at run time. The eval passes NU1701 as a warning; `migrate --build` keeps the app's setting. Both list each such
  package ([ADR 0185](../docs/decisions/0185-report-dotnet-framework-only-packages.md)): each needs an upgrade to a
  .NET build or a replacement before the app can run. An organisation's own framework may need its owner's permission
  to port: UC Davis's UCDArch is licensed for noncommercial use only.
- `System.DirectoryServices` and `System.Drawing.Common` compile everywhere and throw `PlatformNotSupportedException`
  off Windows. Hosting on Linux needs a replacement, not a package.
- `System.Data.SqlClient` is the old client, kept because the namespaces match. Moving to `Microsoft.Data.SqlClient`
  is a code change: its namespaces differ.
- NUnit 3 removed NUnit 2 APIs (`[ExpectedException]`, `[TestFixtureSetUp]`, `Assert.IsNullOrEmpty`): they show up as
  compile errors after the raise.
- A fixer skips a pin written as a range, a `Version` element, or through central package management, and a
  downgrade reported with more than one higher version.

## Verify

- `dotnet restore` and `dotnet build` with no NU1202, NU1605, NU1510 or NU1603, and no new warnings suppressed in the
  project files (`git diff` on `*.csproj`).
- `dotnet test` runs the raised NUnit projects: the count executed matches the legacy test run.
- The eval baseline shows no regressions ([ADR 0082](../docs/decisions/0082-eval-baseline-regressions-by-stage.md)).
