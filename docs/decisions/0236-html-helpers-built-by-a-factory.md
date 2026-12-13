# 0236: HtmlHelpers built with new come from a factory, with MVC's own services for an empty context

Date: 2026-12-13

## Context

MVC 5 code builds helpers by hand with `new HtmlHelper(viewContext, viewDataContainer)`:
- tests, to call the app's own extension methods: Bonobo, Umbraco (11), NuGet Gallery, Orchard (14). Bonobo and Umbraco
  pass an empty `new ViewContext()` and `new ViewPage()`;
- app code that renders with other view data: Orchard's shapes, SmartStore's controller extensions, Umbraco's form
  helpers.

ASP.NET Core's `HtmlHelper` takes six framework services and is then attached to a view context with `Contextualize`.
An empty test context has no request, so it has no services to take them from.

The alternatives were these:
- a factory that takes the helper from the request's services, or, with no request, from MVC's services built once on
  their own;
- app code only, with tests left with a note. Bonobo's test project would still not build;
- a stub helper in tests, which works only for extension methods that render nothing and throws for the rest.

The owner chose the first.

## Decision

`html-helper-factory` turns `new HtmlHelper(context, container)` into
`global::Root.HtmlHelpers.HtmlHelperFactory.Create(context)`, and writes that class into the project, a test project
included.
- `Create` takes `IHtmlHelper` from `context.HttpContext.RequestServices` and contextualizes it.
- A context with no `HttpContext`, as `new ViewContext()`, gets services built once from `AddControllersWithViews()`,
  and an empty view context of them. The services get an empty `ApplicationPartManager`, so MVC does not load the
  app's assembly to look for controllers.
- `new ViewPage()` and an argument-less `new ViewDataContainer()` carried no view data of their own and are dropped. Any
  other container becomes `Create(context, (container).ViewData)`, a copy of the context with that view data, which is
  what the helper read in MVC 5.

## Consequences

- Bonobo's and Umbraco's helper tests run as written, against ASP.NET Core's real helper.
- A test that renders gets ASP.NET Core's HTML, which can differ from MVC 5's (attribute order, validation attributes):
  such a test then fails on that difference, which is the migration's to look at.
- Left: `new HtmlHelper<T>(...)`, a container whose type has no `ViewData` (a mocked `IViewDataContainer` in Orchard's
  and NuGet's tests), and helpers built only for `AntiForgeryToken()`, which `IAntiforgery` replaces.
- `quelvo eval --baseline`, with MSTest's test SDK from the same PR: Bonobo Git Server builds clean for the first time,
  test project included, and its tests run: 57 of 327 pass. The rest need a SQL Server (99), EF6's SQLite provider
  registered without app.config (98), or the configuration holder set up in tests (73). Under ADR 0147 as amended, a
  first test run is better, not a regression. Umbraco, Orchard, NuGet Gallery and SmartStore lose 45 errors between them;
  SmartStore's `RenderAction` on the helper (1) is now reached. Totals 1,253 → 1,251 visible, 42,926 → 42,881 hidden.
