# 0079: The Global.asax codemod keeps an Autofac container through its ASP.NET Core integration

Date: 2026-12-06

## Context

After ADR 0078, `quelvo eval` on eShop MVC reported 7 errors, 5 of them in `Global.asax.cs`. Two came from the
`Autofac.Integration.Mvc` and `Autofac.Integration.WebApi` usings of `RegisterContainer()`, which builds the container,
hands it to MVC 5 and Web API 2, and keeps it in a field. `ConfigDataBase()` then resolves the EF6 initializer from that
field. Two more were usings of `System.Web.Optimization` and `System.Web.Routing`, which the route and bundle
translations (ADR 0076, 0077) had already left with nothing to use them.

The `di-container-to-builtin` recipe and the eShop hand migration agree: when the container has a supported ASP.NET
Core integration, keep it (`AutofacServiceProviderFactory`, the modules unchanged) and leave the move to built-in DI
for later. `package-map` already maps `Autofac.Mvc5`, `Autofac.WebApi2` and `Autofac.Web` to
`Autofac.Extensions.DependencyInjection`.

In quelvo-corpus, `Global.asax` containers appear in eShop MVC (the shape above) and NuGet Gallery's `AutofacConfig`,
which uses `PropertiesAutowired`, `AutofacWebTypesModule` and `RegisterFilterProvider` and is skipped anyway (OWIN).

## Decision

- **`global-asax-program` moves a container** when `Application_Start` runs `M();` or `field = M();`, where `M` is a
  parameterless method of the global class that does `new ContainerBuilder()` into a local, and the project has the
  `Autofac.Extensions.DependencyInjection` package. All or nothing, as for the other methods: on any problem, nothing
  about the container changes and a note names the lines and why.
- **What `Program.cs` gets**, before `AddControllersWithViews`:
  `builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())` and, when anything else is registered,
  `builder.Host.ConfigureContainer<ContainerBuilder>(...)` with the method's statements. The builder local becomes the
  lambda parameter, renamed `containerBuilder` when it was `builder` or `app` (the names `Program.cs` uses).
  `ConfigurationManager.AppSettings["k"]` and `.ConnectionStrings["k"].ConnectionString` become
  `builder.Configuration` reads, as `configuration-injection` would write them (appsettings.json keeps the keys at the
  root).
- **Dropped**: `RegisterControllers`/`RegisterApiControllers` (chained only with a lifetime; ASP.NET Core creates the
  controllers and resolves their parameters from Autofac), `Build()`, `return`, `SetResolver` and
  `DependencyResolver` assignments, and locals only they read.
- **Left with a note**: filter, model binder and view sources, `AutofacWebTypesModule`, `PropertiesAutowired` on
  controllers, statements using the built container, `this` or another member of the global class, locals named
  `builder` or `app`, and other `ConfigurationManager` use.
- **Startup code that needs the container**: a later `N();` in `Application_Start` calling a parameterless void method
  that reads the container field moves to a block right after `builder.Build()`, with
  `var <field> = app.Services.GetAutofacRoot();` before it, so its `Resolve…` calls stay as written. Only `Resolve…`
  calls on the field are allowed. If any member left in the class reads the field, nothing moves.
- **`InstancePerRequest()`** left in the project (modules included) gets a note: it throws on ASP.NET Core; use
  `InstancePerLifetimeScope()`. It is not rewritten: no corpus app uses it.
- **Dead usings**: a rewritten `Global.asax.cs` loses its usings of `System.Web.Optimization`, `System.Web.Routing`
  and `Autofac.Integration.*` once none of a short list of those namespaces' identifiers is left. They do not exist
  on .NET 10, so such a using can only fail to compile.

## Consequences

- eShop MVC in `quelvo eval`: from 7 errors to 3 (`CS0234` x2, `CS0246` x1). Left: `HttpApplication` (the class still
  holds `Session_Start` and `Application_BeginRequest`), a `System.Runtime.Remoting.Messaging` using, and
  `System.Web.Hosting` in `CatalogDBInitializer`. `Program.cs` has no errors.
- Checked at run time on macOS, in a scratch copy with those three and the `Server.MapPath` behind them removed by
  hand, and `UseMockData=true`: `/api/brands` answered 200, so services come from Autofac. `/` answered 500 because
  session is not configured (noted, next slice); with `AddSession`/`UseSession` added by hand, `/`,
  `/Catalog/Details/1` and `/api/files` answered 200. The database path (`ConfigDataBase` with `UseMockData=false`)
  needs SQL Server and is not checked.
- Not covered: containers built inline in `Application_Start` or in a static `App_Start` class (`AutofacConfig`), and
  other containers (Unity, Ninject, Simple Injector). They stay in `Global.asax.cs` with the "still holds" note.
- The generated header no longer says dependency injection is missing; it points at what `Global.asax.cs` still holds.
- Update, 2026-12-06: the corpus survey above was incomplete. Besides eShop and NuGet Gallery, five synthetic apps set
  up Autofac: `static-context-app` inline in `Application_Start`, with `InstancePerRequest` (so a corpus app does use
  it), and the four template-family apps through `AutofacConfig.Register()`. Both shapes are among those not covered
  and stay in `Global.asax.cs` with the "still holds" note.
- Update, 2026-12-07: a container built in a static `App_Start` class (`AutofacConfig.Register()`) now moves too, MVC 5
  provider registrations with nothing to do are dropped, and moved `InstancePerRequest()` registrations become
  `InstancePerLifetimeScope()`. Until then they kept `InstancePerRequest()` with no note
  ([ADR 0083](0083-autofac-config-class-unused-providers-request-scope.md)).
