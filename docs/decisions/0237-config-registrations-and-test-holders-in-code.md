# 0237: Database providers registered in code; test projects set up the holders

Date: 2026-12-13

## Context

Two things a .NET Framework app took from its config files are gone on .NET 10.

1. **Database providers.** `<system.data><DbProviderFactories>` registered ADO.NET providers, and EF6's
   `<entityFramework><providers>` registered EF6 providers. .NET 10 reads neither: `DbProviderFactories.GetFactory`
   knows only factories registered in code, and EF6 finds no provider. Bonobo, Orchard, SmartStore and Umbraco
   register providers this way. Bonobo's SQLite mode fails, and with it 98 of its tests.
   - Separately, System.Data.SQLite 1.0.x ships native code only for Windows, Linux x64 and Intel Macs.
2. **Holders in tests.** Code that read `ConfigurationManager` or `DependencyResolver.Current` reads through holders
   that `Program.cs` sets up (ADRs 0165, 0229). A test project has no `Program.cs`, so the first read throws (73 of
   Bonobo's tests for configuration, 96 for services). On .NET Framework, the same code read the test project's
   `App.config`, and MVC's default resolver.

The alternatives were these:
- providers: registrations generated in code, or a note for each project;
- tests: the test project sets the holders up, or a holder that falls back to empty everywhere, or a note.

A fallback in the holder would let a web app whose `Program.cs` misses the setup read nulls silently. ADR 0165 chose
to fail loudly instead. The owner chose generated code for both.

## Decision

- `provider-registrations` writes `ProviderRegistrations.cs` into a project whose `Web.config`, or `App.config`,
  registers providers. Its `[ModuleInitializer]` runs when the assembly loads:
  - `DbProviderFactories.RegisterFactory(invariant, type)` for each factory the config adds, after its `<clear/>` and
    `<remove>`. The type name is the config's. A type that is not there fails only when that provider is asked for.
    That is lazy, checked on .NET 10;
  - each EF6 provider is added on `DbConfiguration.Loaded`, from the type's static `Instance`, as EF6 read it from the
    config. This adds to the app's own `DbConfiguration` instead of replacing it, since EF6 allows one per app;
  - written only for projects on .NET, and the EF6 part only with the `EntityFramework` package.
- The package map moves System.Data.SQLite and Core 1.0.x to `System.Data.SQLite` 2.0.3 with
  `SQLitePCLRaw.lib.e_sqlite3` 3.53.3, and `System.Data.SQLite.EF6` to 2.0.3, and drops `System.Data.SQLite.Linq`.
  It has no 2.0. Together they ran ADO.NET and EF6 queries on .NET 10 on Apple Silicon.
- `test-configuration` writes `TestConfiguration.cs` into a test project, an SDK-style project with a test framework
  or the test SDK. Its `[ModuleInitializer]` sets up every holder of the project and of the projects it references
  that the project does not set up itself:
  - configuration holders get `appsettings.json` from the test output, or nothing. `webconfig-to-appsettings` now
    moves a test project's `App.config` settings there, and the file is copied to the output. Reads return what the
    `App.config` gave, or null;
  - services holders get MVC 5's default resolver: null for an interface or abstract class, otherwise a new instance,
    or null when one cannot be made, and no services for a list.
- The app's own holders are unchanged: a web app whose `Program.cs` lacks the setup still fails at the first read.

## Consequences

- Bonobo's SQLite mode works again, and its tests run against SQLite in memory on any platform.
- Providers named in config but missing from the packages, such as SQL Server Compact, still fail when asked for, as
  they would have on .NET Framework without the provider installed.
- Tests see null for settings and services that nothing configured, as on .NET Framework. Tests that set up services
  of their own keep doing so.
- `quelvo eval --baseline`: 0 regressions. Bonobo Git Server's tests: 228 of 327 pass, up from 57. Every one of the 99
  left needs a SQL Server, which the eval machine does not have. Orchard gains 2 errors of a kind its baseline has 4 of:
  the eval's compile check does not resolve its modules' own namespaces (`Orchard.Email`).
