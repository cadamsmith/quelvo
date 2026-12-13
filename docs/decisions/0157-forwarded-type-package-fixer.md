# 0157: A build fixer adds the package a forwarded .NET Framework type now lives in

Date: 2026-12-10

## Context

After ADR 0156, three eval entries stopped on CS1069: "The type name 'T' could not be found in the namespace 'N'. This
type has been forwarded to assembly 'A'... Consider adding a reference to that assembly." The type was part of .NET
Framework. On .NET 10 the reference assemblies still name it, but it ships in a package of the same name as `A`.

| Entry | Types | Forwarded to |
| --- | --- | --- |
| `ucd-purchasing` | `SqlConnection` | `System.Data.SqlClient` |
| `synthetic-webforms` | `SqlParameter` | `System.Data.SqlClient` |
| `smartstore-net` | `ApplicationSettingsBase` and the settings attributes | `System.Configuration.ConfigurationManager` |
| `smartstore-net` | `SyndicationFeed`, `SyndicationItem` | `System.ServiceModel.Syndication` |
| `smartstore-net` | `AspNetHostingPermissionLevel` | `System.Security.Permissions` |

Only the build knows which forwarded types an app really uses. The compiler names the assembly, so the fix needs no
judgment once the package is known.

## Decision

- **A new build fixer, `forwarded-type-package`,** runs after the two existing ones (ADR 0146). For each CS1069, it
  reads the forwarded assembly from the message and adds the package of the same name to the project the error names.
  It adds nothing if that project already references the package at any version.
- **Only packages on its list, one entry per real run.** An assembly not on the list (`System.Web`, for one) is left
  for a person.
- **Versions:** the runtime packages take 10.0.15, the release the codemods pin (ADRs 0078, 0094, 0156).
  `System.Data.SqlClient` takes 4.9.1, its last release, with no deprecation flag or known vulnerability on nuget.org on
  2026-12-10.
- **`System.Data.SqlClient`, not `Microsoft.Data.SqlClient`.** The newer client has other namespaces, so moving to it
  is a code change, not a build fix. That move is open for a codemod or recipe. EF6 apps already get the newer client
  for EF's own connections: `package-map` moves them to EF 6.5 with `Microsoft.EntityFramework.SqlServer`.

## Consequences

- **Eval against the ADR 0156 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `synthetic-webforms`: 154 distinct errors to 146, with no CS1069 left.
  - `smartstore-net`: 239 to 188, with no CS1069 left.
  - `ucd-purchasing`: still at the build stage, so the eval reports it as "same", but it got further. `Purchasing.Core`
    now builds, so MSBuild reaches the projects behind it. The count rises from 1 to 208 because those projects are
    compiled for the first time. 207 of the errors are WCF client code in `Purchasing.WS`'s generated service
    references (`System.ServiceModel`), and 1 is .NET Remoting in `Purchasing.Jobs.Common`. WCF is outside the current
    scope (CLAUDE.md), so they stay as they are.
- A type forwarded to an assembly whose package has another name would need its own entry, with the package id. None of
  the four packages so far does.
