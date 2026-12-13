# 0156: A library whose code names IConfiguration gets the configuration abstractions package

Date: 2026-12-10

## Context

ADR 0153 found that UC Davis Purchasing stopped at 6 compile errors that Quelvo caused. `configuration-injection`
(ADR 0042) rewrote `Purchasing.Core`'s `ConfigurationManager` reads to an injected
`Microsoft.Extensions.Configuration.IConfiguration`. `Purchasing.Core` is a class library on `Microsoft.NET.Sdk`
with no ASP.NET Core framework reference (it names no System.Web pipeline type, so `aspnetcore-framework-reference`
leaves it), and nothing gave it the package `IConfiguration` lives in. A web app gets it from the Web SDK. Every
project that depends on `Purchasing.Core` was blocked behind it.

`configuration-injection` is a one-file codemod, so it can't add a package.

## Decision

- **A new project codemod, `configuration-package`, runs right after `configuration-injection`.** In an SDK-style
  project that is not on the Web SDK, when the project's own C# code names `IConfiguration` (Roslyn, so comments and
  strings don't count), it adds `Microsoft.Extensions.Configuration.Abstractions` 10.0.15. That is the runtime package
  release `binary-formatter-compat` and `httpruntime-cache-to-memorycache` already pin.
- **It adds nothing when the project file already brings the type:** a `FrameworkReference` to
  `Microsoft.AspNetCore.App`, or a `PackageReference` to any `Microsoft.Extensions.Configuration` package (they all
  depend on the abstractions).
- **A separate step, not a change to `configuration-injection`.** That codemod stays a one-file rewrite. The package
  follows from the code, whoever wrote `IConfiguration` there, as `httpruntime-cache-to-memorycache` adds its package.

## Consequences

- **`ucd-purchasing` goes from 6 compile errors to 1.** Against the ADR 0155 baseline (SDK 10.0.405): 0 regressions,
  0 better, 0 new. The entry still fails at the build stage, so the eval calls it "same" and lists the change as a
  delta. The baseline is regenerated. The four `IConfiguration` errors and the two missing `Microsoft.Extensions`
  namespaces are gone. The one left is CS1069 in `Purchasing.Core/Services/DbService.cs`: `SqlConnection` from
  `System.Data.SqlClient`, which .NET Framework had built in and .NET 10 ships as a package. synthetic-webforms and
  SmartStoreNET stop on the same error code.
- A library that names `IConfiguration` only through a package that brings it transitively (other than the ones above)
  gets a direct reference it didn't need. It is harmless: the same version line as the runtime.
