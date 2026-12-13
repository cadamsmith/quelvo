# 0169: Runtime packages that codemods add are pinned at 10.0.16

Date: 2026-12-10

## Context

GHSA-jhxf-6qff-p2jg (high, published 2026-12-10) covers .NET runtime packages up to 10.0.15, including
`Microsoft.Bcl.Cryptography`, `System.Text.Json` and `System.Formats.Cbor`. Quelvo's own build was fixed in #244 by
pinning `Microsoft.Bcl.Cryptography` 10.0.16 in `Directory.Packages.props`.

Codemods and one build fixer also add runtime packages to the customer's migrated projects, all at 10.0.15:

- `HttpRuntimeCacheCodemod.CachingVersion`: `System.Runtime.Caching`, and through `namespace-packages` also
  `System.DirectoryServices` and `System.DirectoryServices.AccountManagement`;
- `BinaryFormatterCompatCodemod.FormattersVersion`: `System.Runtime.Serialization.Formatters`;
- `ConfigurationPackageCodemod.AbstractionsVersion`: `Microsoft.Extensions.Configuration.Abstractions`;
- `PackageMapCodemod`'s EF6 entry: `System.Security.Cryptography.Pkcs`;
- the `forwarded-type-package` fixer: `System.Configuration.ConfigurationManager`, `System.ServiceModel.Syndication`,
  `System.Security.Permissions`.

The owner chose to raise them in a round of questions (Status comment on #3, 2026-12-10).

## Decision

- Every runtime package version above moves from 10.0.15 to 10.0.16, the patched release. NuGet has 10.0.16 for each
  of them (checked 2026-12-10). The pins move together, as before, so a migrated app gets one runtime patch level.
- `System.Data.SqlClient` stays at 4.9.1: it isn't a runtime package and isn't in the advisory.
- No codemod or fixer adds `System.Text.Json` or `System.Formats.Cbor` as a package reference, so there is nothing to
  raise for them. An app's own references to them are the app's, as with any other package.

## Consequences

- A migrated app no longer gets an advisory warning (NU1903) from a package Quelvo added. The eval runs with NuGet's
  audit off (ADR 0150), so it can't show this; `quelvo migrate --build` would.
- **Eval against the ADR 0168 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated:
  only the five fix descriptions that name the version change.
- The next runtime patch that fixes an advisory means the same edit again: the four constants, the Pkcs entry and the
  fixer's list.
