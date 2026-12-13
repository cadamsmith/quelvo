# Third-party DI container to built-in DI

## Detect

- Packages: `Unity`, `Unity.Mvc5`, `Ninject`, `Ninject.MVC5`, `Autofac`, `Autofac.Mvc5`.
- `DependencyResolver.SetResolver(...)`, `UnityConfig`, `NinjectWebCommon`, container modules.
- `quelvo scan` finding `QV1002` for `Unity.Mvc5` (HIGH: it has no modern version).

## Steps

1. If the container has a supported ASP.NET Core integration (Autofac: `Autofac.Extensions.DependencyInjection`),
   keep it for the migration: `UseServiceProviderFactory(new AutofacServiceProviderFactory())` and register the
   existing modules unchanged. Moving to built-in DI is then a separate, later change. The `global-asax-program`
   codemod does this for an Autofac container built in a `Global.asax.cs` method
   ([ADR 0079](../docs/decisions/0079-autofac-container-in-program.md)) or in a static `App_Start` class such as
   `AutofacConfig.Register()` ([ADR 0083](../docs/decisions/0083-autofac-config-class-unused-providers-request-scope.md)),
   or in `Application_Start` itself, when nothing else runs between its statements
   ([ADR 0119](../docs/decisions/0119-autofac-container-inline-in-application-start.md)).
   Otherwise (Unity.Mvc5, Ninject.MVC5), continue below.
2. List every registration with its lifetime.
3. Recreate the registrations with `Microsoft.Extensions.DependencyInjection` in `Program.cs`.
4. Map lifetimes: per-request → `Scoped`, singleton → `Singleton`, transient → `Transient`.
5. Replace service-locator calls (`DependencyResolver.Current.GetService`) with constructor injection. In a
   controller, `mvc-api-moves` first makes them `HttpContext.RequestServices.GetService...`, the same request scope
   ([ADR 0112](../docs/decisions/0112-dependency-resolver-in-controllers.md)), so the app builds; other classes are
   left to fail to compile.
6. A filter provider that injects into filter attributes (Unity's `FilterAttributeFilterProvider` subclass,
   `container.BuildUp(filter)`): ASP.NET Core doesn't inject into attributes. Give the filter a constructor with its
   services and apply it with `[ServiceFilter(typeof(X))]` or `[TypeFilter(typeof(X))]`, or register it globally in
   `AddControllers(o => o.Filters.Add<X>())`.
7. Remove the container packages and their bootstrap code.

## Gotchas

- Unity.Mvc5 has no modern version, so this is not optional for Unity apps.
- Features the built-in container lacks: named registrations, property injection, interception, convention scanning. Autofac has a supported ASP.NET Core integration if those are used heavily.
- Unity resolves unregistered concrete types automatically; the built-in container throws.
- Web Forms pages got services by property injection (Autofac's `PropertyInjectionModule`, a public settable
  property on the page). Razor page models are built by the container: take the service in the constructor and keep
  the property if other code reads it. The registrations do not change.
- A kept Autofac container also resolves ASP.NET Core's own services (`IConfiguration`, `IWebHostEnvironment`), so a
  class that read `ConfigurationManager` can take `IConfiguration` with no registration change.
- Lifetime mismatches (a scoped service captured by a singleton) fail at runtime, not at compile time. Turn on scope validation.
- `InstancePerRequest()` throws on ASP.NET Core: request scopes are not tagged `AutofacWebRequest`. Use
  `InstancePerLifetimeScope()`; the codemod does this in the registrations it moves, and notes the rest.
- `RegisterModelBinders`, `RegisterModelBinderProvider` and `RegisterFilterProvider` have no ASP.NET Core counterpart.
  With no model binders and no filter attribute with a service property, they did nothing and can go. Otherwise,
  bind models with ASP.NET Core's `IModelBinderProvider`, and turn injected filter attributes into `ServiceFilter` or
  `TypeFilter` with constructor injection.

## Verify

- Start the app with `ValidateOnBuild` and `ValidateScopes` enabled.
- Replay covers every controller: a missing registration shows up as a 500 on the first request to it.
