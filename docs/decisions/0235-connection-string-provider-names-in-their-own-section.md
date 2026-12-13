# 0235: Connection string provider names go in a section of their own

Date: 2026-12-13

## Context

`webconfig-to-appsettings` (ADR 0047) moves `<connectionStrings>` to `ConnectionStrings:Name`, which is what
`GetConnectionString("Name")` reads. It dropped `providerName`. `configuration-injection` (ADR 0042) and
`configuration-static-accessor` (ADR 0165) rewrite `ConfigurationManager.ConnectionStrings["X"].ConnectionString`.
Code that uses the entry any other way was left and does not compile (#62):
- reading `.ProviderName`. Bonobo checks at startup that a SQLite connection string has `BinaryGUID=false`, and
  BlogEngine picks its database provider by it;
- keeping the entry in a variable, passing it on, or checking it for null, as Umbraco, Orchard, SmartStore, CarrotCake
  and YAFNET do;
- naming the type `ConnectionStringSettings`, as BlogEngine's `DbConnectionHelper` does.

Pointing these reads at `System.Configuration.ConfigurationManager` (the package) compiles but reads nothing: ASP.NET
Core does not load web.config, so the entry is null.

The alternatives were these:
- the provider name in a section of its own, `ConnectionStringProviders:Name`;
- the provider name fixed at migration time, written into the code as a string;
- both values nested under `ConnectionStrings:Name`, as web.config had them. `GetConnectionString("Name")` then
  returns null, so every other read would change too.

The owner chose the first.

## Decision

- `webconfig-to-appsettings` writes each `providerName` that is set to `ConnectionStringProviders:Name`, next to
  `ConnectionStrings`. A transform's `SetAttributes` of `providerName` becomes that environment's override, as a
  connection string's does.
- `connection-string-settings` turns each `ConnectionStrings[name]` of `ConfigurationManager` or
  `WebConfigurationManager` into `ConfiguredConnectionString.Get(name)`. It writes that class into the project's root
  namespace, with `Name`, `ConnectionString` and `ProviderName`, the same constructors, and `ToString()` returning the
  connection string. `Get` reads both sections through the project's `CurrentConfiguration` holder (ADR 0165), in
  instance code too, so one rewrite serves every place.
- The class behaves as `ConnectionStringSettings` did on .NET Framework, checked against the reference source:
  - `Get` returns null when the name is not configured;
  - a provider name that was never set reads `""`, not null. Code that calls `ProviderName.ToLowerInvariant()` keeps
    working.
- The type `ConnectionStringSettings` becomes `global::Root.ConfiguredConnectionString` where only a type can stand,
  for example in declarations, parameters, returns, casts and `new`. A member that happens to have that name keeps
  it. The class has its own name, not `ConnectionStringSettings`, so it cannot clash with `System.Configuration`'s,
  which EF 6.5 brings.
- A file that no longer names `WebConfigurationManager` loses `using System.Web.Configuration;`.

## Consequences

- Bonobo's startup check, and BlogEngine's provider choice, read the values from web.config again, per environment.
- `Name` is the name the code asked for. Configuration keys ignore case, so it can differ in case from web.config's.
- A project uses the class of a project it references directly that has or writes one, so an entry handed from one
  project to another matches (Umbraco's web project and Core, YAFNET, NuGet Gallery's tests). Two projects that do not
  reference each other each get their own.
- Left as they were: the collection itself (`foreach` over it, `Count`), the connection strings of a `Configuration`
  opened from a file, and a `new ConnectionStringSettings(...)` added to them (YAFNET's installer writes web.config).
- `quelvo eval --baseline`, with the `EnumDropDownListFor` shim of the same PR: 0 regressions, NuGet Gallery and BlogEngine
  better. Bonobo's web project compiles with no errors, hidden ones included. Its 2 left are in a test that builds an
  MVC 5 `HtmlHelper` by hand, which the compiler had not reached before. Umbraco and YAFNET unchanged.
