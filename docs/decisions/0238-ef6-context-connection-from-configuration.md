# 0238: EF6 contexts on other providers get their connection from configuration

Date: 2026-12-13

## Context

Bonobo Git Server builds and its tests run (ADR 0237), but the migrated app did not start. These were the first
three things in its way, found by running it on Kestrel, in this order:

1. **`~\` paths.** Bonobo's settings name `~\App_Data\config.xml`. `Server.MapPath` took `\` as well as `/`. The
   helper `server-mappath` writes for a path known only at run time (ADR 0091) took only `~/`, so it threw.
   `CurrentWebHostEnvironment.MapPath` already took both.
2. **`base("name=X")`.** EF6 looks X up in the config file, which ASP.NET Core does not load.
   `ef6-context-configuration` (ADR 0043) handles this for SQL Server: the constructor takes an `IConfiguration`, and
   the context moves to `Microsoft.Data.SqlClient`. It leaves partial contexts. Bonobo's context is partial and on
   SQLite, and the app creates it with `new` in about ten places.
3. **`|DataDirectory|`.** ASP.NET pointed it at `App_Data` for every app. ASP.NET Core sets nothing, so SQLite and
   SqlClient expand it to somewhere else.

For the second, the alternatives were these:
- a connection made from the configured entry, with the entry's provider. The constructors keep their parameters;
- today's `IConfiguration` parameter, extended to partial contexts and other providers. Every `new` of the context
  then breaks, and the build loop or an agent has to fix each one;
- a note, with the fix left to a hand step.

The owner chose the first.

## Decision

- `ef6-context-connection` rewrites `: base("name=X")` to `: base(ConfiguredConnection("X"), true)` in the EF6
  code-first contexts that `ef6-context-configuration` would not move. These are partial contexts, and contexts
  whose `ConnectionStringProviders:X` (ADR 0235) is set to a provider other than SQL Server. The private static
  `ConfiguredConnection` does what EF6 did with the entry:
  - it reads `ConfigurationManager.ConnectionStrings[name]`. `connection-string-settings` runs next and turns that
    into `ConfiguredConnectionString.Get(name)`;
  - it throws EF6's message when the entry is missing;
  - it makes the connection through `DbProviderFactories` with the entry's provider name, or
    `System.Data.SqlClient` when none is set, and the context owns it. `provider-registrations` registers the
    factories (ADR 0237).
- `ef6-context-configuration` leaves a context that has this helper.
- `global-asax-program` sets `DataDirectory` to the content root's `App_Data` right after `builder.Build()`, when a
  Web.config connection string names `|DataDirectory|`.
- The `server-mappath` helper turns `\` into `/` first, as `CurrentWebHostEnvironment.MapPath` does.

## Consequences

- The migrated Bonobo starts on Kestrel and creates its SQLite database in `App_Data`, with no hand step. With its
  OWIN cookie sign-in added by hand, signing in and its main pages work, and that is enough to replay it. That sign-in
  is a hand step in quelvo-corpus's replay script. No codemod handles it, because Bonobo chooses its sign-in provider
  at run time (#61).
- SQL Server contexts keep ADR 0043's rewrite.
- The context's own model cache is unchanged: EF6 keys it by the context type and the provider, not by how the
  connection was made.
