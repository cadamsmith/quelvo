# web.config to appsettings.json

## Detect

- `<appSettings>`, `<connectionStrings>`, custom `<configSections>` in `web.config`.
- `Web.Debug.config`/`Web.Release.config` transforms.
- `ConfigurationManager.AppSettings[...]` / `ConfigurationManager.ConnectionStrings[...]`, often spread across layers.

## Steps

1. Run the `webconfig-to-appsettings` codemod (ADR 0047). It moves `appSettings` and `connectionStrings` to
   `appsettings.json` with every value kept a string, and turns `SetAttributes` transforms of them into
   `appsettings.{Environment}.json` (`Release` becomes `Production`). Its notes list what is left for you: a project
   that already has an `appsettings.json`, transforms with other verbs, `configSource`/`file` sections, `<location>`
   settings, and values that look like secrets. Set `ASPNETCORE_ENVIRONMENT` on each server to the name of its file.
2. Run the `configuration-injection` codemod: it turns `ConfigurationManager` reads in controllers and other
   injectable classes into an injected `IConfiguration` (ADR 0042). In static code, `configuration-static-accessor`
   turns `AppSettings[key]`, `AppSettings.Get(key)` and `ConnectionStrings[name].ConnectionString` into reads of a
   generated `CurrentConfiguration` holder ([ADR 0165](../docs/decisions/0165-static-configuration-accessor.md)),
   and so do instance field and auto-property initializers, which run before any constructor
   ([ADR 0176](../docs/decisions/0176-ucd-purchasing-initializers-remoting-usings-wildcard-versions.md)).
   A `Program.cs` that `global-asax-program` wrote calls `CurrentConfiguration.Configure(app.Configuration)`; other
   projects get a note with that line for each app that runs the code. `configuration-package` adds
   `Microsoft.Extensions.Configuration.Abstractions` to a library that now names `IConfiguration`
   ([ADR 0156](../docs/decisions/0156-configuration-package-for-libraries.md)). `GetSection`,
   `OpenWebConfiguration` and custom sections are left. Later, make static settings helpers an injected class or
   options, and register it.
3. Bind related settings to options classes and inject `IOptions<T>` instead of reading keys by string.
4. Turn each custom config section into an options class.
5. Move `system.web`/`system.webServer` settings (auth, session, custom errors, handlers, request limits) to code in `Program.cs`.
6. Take secrets out of files entirely: environment variables, user-secrets, or a vault.

## Gotchas

- `SmtpClient` on .NET 10 reads no `<mailSettings>`, so `new SmtpClient()` has no server and every send fails.
  The settings move to `Smtp:*` (a transform's SMTP host to that environment's file), and `smtp-client-settings` builds
  the client from them. The SMTP password stays out of the settings files: set `Smtp:Password` from user-secrets or an
  environment variable ([ADR 0191](../docs/decisions/0191-fat-controller-replay-findings.md)).
- `ConfigurationManager` used across layers means class libraries need options or `IConfiguration` passed in. The `System.Configuration.ConfigurationManager` package is a bridge, not a destination.
- `ConfigurationManager.AppSettings[...]` can compile with no package added (EntityFramework 6.5 brings it along)
  and then returns `null`, because there is no `web.config` to read: `bool.Parse(...)` fails at startup with
  `System.ArgumentNullException: Value cannot be null. (Parameter 'value')`. The build gives no hint.
- Views read settings too (`@ConfigurationManager.AppSettings["X"]`): with a package that brings
  `ConfigurationManager` they compile and print nothing. `view-configuration` injects `IConfiguration` into each such
  view and reads `Configuration["X"]` ([ADR 0180](../docs/decisions/0180-session-state-attributes-view-configuration-validateinput-ldap.md)).
- An attribute can't take `IConfiguration` in its constructor: the runtime builds it from the attribute's arguments, and
  a new parameter breaks every use (CS7036). Its reads go through `CurrentConfiguration` (ADR 0183).
- `CurrentConfiguration.Value` throws until `Configure` is called, so a missing setup line fails at the first read
  instead of returning nulls. Tests that reach such code configure it first.
- `appSettings` values are all strings; typed binding can change parsing (booleans, culture-specific numbers).
- Transform logic (`xdt:Transform`) has no equivalent; environment files override whole values. Legacy F5 ran the base
  `Web.config` with no transform, and ASP.NET Core with no environment set runs as `Production`.
- Writing `true`/`false` as JSON booleans changes the text `IConfiguration` returns (`"False"`, not `"false"`).
- A minimal `web.config` still exists when hosting in IIS, but it is not where app settings live.
- Never commit real connection strings or keys while moving them.

## Verify

- Unit test options binding for every settings class.
- Replay behavior that is driven by settings (page sizes, feature flags, limits).
- After the move, no `ConfigurationManager` call should be left (`quelvo scan` finding `QV2007`).
