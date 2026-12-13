# Keep EF6 running on .NET 10

## Detect

- Package `EntityFramework` 6.x (`quelvo scan` finding `QV1004`).
- `DbContext` from `System.Data.Entity`; `.edmx` files (database-first); `<entityFramework>` section in `web.config`.

## Steps

1. Upgrade to the latest EF 6.x package, which supports modern .NET.
2. Move the connection string and provider setup from `web.config` to code-based configuration (`DbConfiguration`) and `appsettings.json`.
   A context constructed with `base("name=X")` fails on first use with `System.InvalidOperationException: No
   connection string named 'X' could be found in the application config file.`: pass the string in (a constructor
   taking it, or `IConfiguration`).
   The `ef6-context-configuration` codemod does this and step 4's attribute for code-first contexts (ADR 0043).
   For database-first (EDMX) contexts, `ef6-edmx-provider` keeps the constructor's parameters and reads the string
   through the `CurrentConfiguration` holder, which `configuration-holder-setup` sets up in `Program.cs` even when the
   context is in a library ([ADR 0188](../docs/decisions/0188-edmx-models-to-microsoft-data-sqlclient.md)). Base
   contexts get a note: do those by hand.
3. Register the `DbContext` in DI as scoped.
4. For SQL Server, move to `Microsoft.Data.SqlClient` with the matching EF6 provider package
   (`Microsoft.EntityFramework.SqlServer`) and `[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]` on the
   context. If the app has its own `DbConfiguration`, register `MicrosoftSqlProviderServices` there instead: EF6 allows
   one configuration per AppDomain. An EDMX model also needs `Provider="Microsoft.Data.SqlClient"` in its SSDL and
   `provider=Microsoft.Data.SqlClient` in its EntityClient connection string, and the designer needs them switched
   back to open it. `ef6-edmx-provider` and `ef6-edmx-connection-strings` do both, together or not at all (ADR 0188).
5. Do **not** move to EF Core in the same migration. That is a separate, later project.

## Gotchas

- Combining the framework migration with an EF Core rewrite mixes two sources of behavior change; keep the scope separate.
- Skip step 4 and **nothing fails**: EF 6.5 runs on the deprecated `System.Data.SqlClient`, which the EntityFramework
  package brings along. Only a stack trace (`at System.Data.SqlClient.SqlConnection.Open()`) or the loaded assemblies
  show it.
- `Microsoft.EntityFramework.SqlServer` 6.5.2 → `Microsoft.Data.SqlClient` 6.1.4 → `System.Security.Cryptography.Pkcs`
  9.0.11, which has known vulnerabilities (NU1902, NU1903). Reference a patched version directly.
- LocalDB is Windows-only: elsewhere, `System.PlatformNotSupportedException: LocalDB is not supported on this
  platform.` On Windows, LocalDB accepted `Microsoft.Data.SqlClient`'s default `Encrypt` setting (eShop MVC CI).
- Initializers that run seed scripts from disk read them relative to the app's base directory, which moved (see
  [sdk-style-conversion](sdk-style-conversion.md)).
- An SDK-style project embeds an EDMX model only with an explicit `<EntityDeploy Include="X.edmx" />`: EF 6.5's
  default item is not added, and the build says nothing. `sdk-style-conversion` keeps the legacy item
  ([ADR 0187](../docs/decisions/0187-keep-entitydeploy-items.md)).
- `Microsoft.Data.SqlClient` encrypts connections by default; `System.Data.SqlClient` didn't. A server without a
  trusted certificate refuses the connection. `ef6-edmx-connection-strings` writes `Encrypt=False` where an EDMX
  connection string doesn't say, to keep the old behaviour; a code-first connection string needs it by hand.
- An EDMX context file is generated: regenerating it from the model undoes `ef6-edmx-provider`'s change.
- EDMX designer tooling is limited outside Visual Studio on Windows; database-first models may need to keep being edited on the old toolchain or be converted to code-first.
- `TransactionScope` with multiple connections escalated to MSDTC, which is not available on Linux.
- Also in the data area, with their own costs: LINQ to SQL, typed DataSets, Enterprise Library, heavy stored procedures.

## Verify

- Replay on identical DB snapshots and diff DB side effects, not only responses.
- Compare generated SQL for the hot queries if performance matters.
- Integration tests for the critical write flows.
