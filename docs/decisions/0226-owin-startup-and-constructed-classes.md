# 0226: Program.cs beside an OWIN Startup; configuration in classes the code creates with new

Date: 2026-12-13

## Context

The owner chose to get Bonobo Git Server building end to end (#37, 2026-12-13). Two existing rules stood in the way.

- **`global-asax-program` skipped any project with an OWIN `Startup`** (ADR 0076): "its pipeline must be merged by
  hand". Bonobo's `Startup.Configuration` only asks the container for an authentication provider and calls its
  `Configure(app)`. Because of that one method, Bonobo got no `Program.cs` at all. Its routes, bundles, session and
  setup stayed in `Global.asax`, where they fail to compile: about 70 of its 230 errors, plus CS5001 ("no Main").
  NuGet Gallery has the same mix.
- **`configuration-injection` adds an `IConfiguration` constructor parameter** (ADR 0042) and accepts that a `new X()`
  then fails to compile, because the failure is loud. In Bonobo that is `new HomeController()` in `Application_Error`,
  `new DiagnosticReporter()` and a static `new HostingEnvironmentPathResolver()`, and in its tests `new ADTestSupport()`
  four times: 7 errors. Umbraco has 14 more. Each one needs a person to thread `IConfiguration` through code that never
  had it, while `configuration-static-accessor` (ADR 0165) already offers a holder that needs no threading.

## Decision

- **`global-asax-program` writes `Program.cs` even when the project has an OWIN `Startup`.**
  - The `Startup` class is left as it is.
  - Each `Configuration(IAppBuilder)` gets a note naming the calls it makes. The note says that ASP.NET Core does not
    run it, and that authentication and any other OWIN middleware are off until a person moves them to `Program.cs`.
  - The OWIN pipeline is not translated. Authentication middleware is a design decision for the owner, not a
    mechanical rewrite.
  - The other skips stay: a project with its own `Program.cs` or `Main`, and Web Forms pages.
- **`configuration-injection` leaves a class that the project's code creates with `new`.**
  - The check is textual: `new X(` anywhere in the project's C#, so a match inside a comment also counts.
  - `configuration-static-accessor` rewrites that class's reads to `CurrentConfiguration.Value`, as it does for
    static code, initializers and attributes (ADR 0165, 0176, 0183).
  - The two steps run back to back, so both see the same set of classes.
  - `configuration-injection` is now a project codemod. Its per-file form stays for its tests.

## Consequences

- An app with an OWIN `Startup` now gets a `Program.cs`, and it builds further. It runs **without** its OWIN middleware
  until the note is acted on. The note is in the report. Replay would show the difference as 401s or redirects where
  the legacy app signed users in.
- A class that is both injected elsewhere (through DI) and created with `new` reads through the holder. The value is
  the same, because both read the app's configuration.
- A `new X()` that `global-asax-program` deletes before `configuration-injection` runs does not count, because it is
  already gone.
- Eval, 2026-12-13, with this round's other fixes (the Razor `@@` fix inside parentheses, CSS rewrite wrappers read as
  `CssRewriteUrlTransform`, usings of deleted `App_Start` namespaces dropped):
  - Bonobo: 15 errors in the failing project (was 20) and 157 hidden (was 202).
  - Umbraco: 4,134 hidden (was 4,157).
  - The bar drops from 206 causes and 7,842 errors to 198 and 7,611.
  - No regressions.
