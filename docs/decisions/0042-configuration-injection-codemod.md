# 0042: `ConfigurationManager` reads become an injected `IConfiguration`, only where a constructor parameter reaches

Date: 2026-11-27

## Context

Codemod rank 6 in #26 (eShop MVC log entry 16): on ASP.NET Core, `ConfigurationManager.AppSettings["X"]` still
compiles, because EntityFramework 6.5 brings `System.Configuration.ConfigurationManager` along, and returns null at
run time. The hand migration fixed it by injecting `IConfiguration`. #26 calls this the hardest mechanical rewrite on
the list, because it needs a constructor parameter, not just a new expression.

The reads sit in three kinds of place in the corpus: instance members of controllers and services (eShop's
database initializer, the template family's training, permits and assets controllers, the fat-controller app's
reports controller, the read-only API's health controller), static helpers (every template family app's
`Infrastructure/AppSettings.cs`, the static-context app's `SiteSettings`, the platform package's `PlatformConfig`),
and `Global.asax`.

## Decision

`configuration-injection` is a file codemod (`ICodemod`), syntax only:

- `ConfigurationManager.AppSettings["X"]` and `.AppSettings.Get("X")` become `configuration["X"]`;
  `ConfigurationManager.ConnectionStrings["X"].ConnectionString` becomes `configuration.GetConnectionString("X")`.
  `WebConfigurationManager` is treated the same.
- It rewrites only reads in instance members of a class that can take a constructor parameter cleanly: not static,
  abstract or partial, no primary constructor, at most one instance constructor, which must be public with a block
  body, not derived from `HttpApplication` or a Web Forms page, user control or master page, and not a test class
  (a test framework attribute on the class or its members). The class gets a
  `private readonly IConfiguration` field and an `IConfiguration configuration` parameter, or a new public
  constructor. An existing `IConfiguration` field is reused. A class that already uses the name `configuration` or
  `_configuration` anywhere is left alone, so the new name cannot be shadowed.
- The field follows the class's naming: `_configuration` if an instance field starts with an underscore or there
  are none, otherwise `configuration`, assigned with `this.`.
- `using Microsoft.Extensions.Configuration;` is added; `using System.Configuration;` is replaced only when no other
  `System.Configuration` type is left in the file.
- Everything else is left: static helpers, initializers, constructor initializers, `ConnectionStrings["X"]` used for
  more than `.ConnectionString`, index reads, other `AppSettings` members. `quelvo scan` rule QV2007 still finds them.

Static helpers are the common shape (a typed wrapper in every template family app) and are deliberately not
rewritten. Making one injectable changes how every caller reaches it: a DI registration, or a static accessor set at
startup. That is a design choice per app, not a mechanical rewrite.

Keys are kept as written. `IConfiguration` reads `"Section:Key"` as a path, which is also how a flat
`"Section:Key"` property in `appsettings.json` is read, so keys with colons keep working.

## Consequences

- The silent null is removed where the codemod can reach. A changed constructor breaks a `new` of the class, or a
  derived class's constructor, at compile time: loud, and left for the migration to fix.
- Values still live in `Web.config` until the `web.config` → `appsettings.json` codemod (#2, Migrate) exists. Until
  then the rewritten reads also return null, which is no worse than before.
- A class library rewritten by it needs `Microsoft.Extensions.Configuration.Abstractions`; the package map does not add
  it yet.
- Static settings wrappers stay a recipe step (`webconfig-to-appsettings`) and a QV2007 finding.
- Amended 2026-11-27: the first wide-tier run (cadamsmith/quelvo-corpus#26) changed NuGet Gallery's
  `AppConfigIsCorrectlyApplied`, an xUnit test class. xUnit cannot pass an `IConfiguration`, so the test would fail
  to start. Test classes are now left alone.
