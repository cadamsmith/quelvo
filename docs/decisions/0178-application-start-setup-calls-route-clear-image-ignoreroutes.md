# 0178: Application_Start's own setup calls move after Build(); a first routes.Clear() and image IgnoreRoutes go

Date: 2026-12-10

## Context

After ADR 0177, `global-asax-program` still left most of `ucd-purchasing`'s startup in place. A `quelvo migrate` run
on a copy gave these reasons:

- **`Application_Start` held lines it doesn't translate:**
  - `ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;`
  - `AutomapperConfig.Configure();`
  - `LogConfig.ConfigureLogging();`
- **`RouteConfig.RegisterRoutes` was left** for two lines: `routes.Clear();` and
  `routes.IgnoreRoute("{*allappleicon}", new { allappleicon = @"apple-touch-icon-.*\.png(/.*)?" });`.
- **`BundleConfig.RegisterBundles` was left** for several reasons: `FileSetOrderList.Clear()`, `IncludeDirectory`,
  includes that match no file, and a helper method that adds more bundles.

Calls to the app's own static setup methods are a common shape in MVC apps (AutoMapper, logging). `LogConfig` reads
settings through the `CurrentConfiguration` holder (ADR 0165), which throws until it's configured after `Build()`.
`Application_Start` ran once, before the first request. `Program.cs` after `Build()` runs at the same point in the
app's life.

## Decision

- **The app's own setup calls move to `Program.cs`.** A statement in `Application_Start` that calls a parameterless,
  non-generic, static `void` method of a class declared once in the project, and not nested, moves. So does an
  assignment to a `ServicePointManager` property. They go:
  - in their original order;
  - after `var app = builder.Build();`, the accessor setup and any container code, so holders such as
    `CurrentConfiguration` are set first;
  - under the comment `// Application_Start's own setup, in its order (ADR 0178).`
  - with a using for the class's namespace (and `System.Net` for `ServicePointManager`).
- **A method that sets MVC's or Web API's own registries is not moved:** `DependencyResolver`, `GlobalConfiguration`,
  `RouteTable`, `GlobalFilters`, `BundleTable`, `ViewEngines`, the model binder and provider registries, and the like.
  Such a method is setup to translate, like an Autofac config that sets the resolver, and stays with its note.
- **`ServicePointManager` settings are kept as written** (the plan agreed with the owner). They still apply to
  `WebRequest` and `WebClient`, with warning SYSLIB0014. Dropping them would change which TLS versions those use.
- **`routes.Clear()` as the first statement of `RegisterRoutes` is dropped** when the project has no
  `AreaRegistration`. The table is empty at that point, so it removes nothing. With areas registered first, it
  removed their routes, and the method is left as before.
- **An `IgnoreRoute` whose catch-all is constrained to an image file type is dropped,** as the favicon one is
  (ADR 0158). The types are `.png`, `.ico`, `.gif`, `.jpg`/`.jpeg`, `.svg` and `.webp`. The static files middleware
  serves the file from `wwwroot`. One it can't serve matches no controller and gets 404, as before. Other
  `IgnoreRoute` calls are still left, `robots.txt` included.
- **Bundles are not in this change.** ucd-purchasing's `BundleConfig` needs `FileSetOrderList.Clear()`,
  `IncludeDirectory`, includes that match no file, and a helper method.

## Consequences

- **Eval against the ADR 0177 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 48 to 45 distinct errors. The `System.Web.Routing` and `RouteCollection` errors in
    `RouteConfig.cs` and `Global.asax.cs` are gone.
  - Its `Program.cs` now maps the default route and runs `ServicePointManager.SecurityProtocol = ...`,
    `AutomapperConfig.Configure()` and `LogConfig.ConfigureLogging()` after `Build()`. A migration run on a copy
    showed it.
  - `Global.asax.cs` still holds only `BundleConfig.RegisterBundles(...)`.
  - No other entry changed.
- A moved setup method runs as it did, with whatever it still uses from System.Web. Those uses fail to compile in
  their own files, where the other codemods' rewrites apply.
