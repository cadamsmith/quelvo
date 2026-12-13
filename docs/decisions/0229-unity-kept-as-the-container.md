# 0229: Unity stays the container, through Unity.Microsoft.DependencyInjection; MVC's DependencyResolver.Current reads a services holder

Date: 2026-12-13

## Context

On 2026-12-13 the owner chose to keep Unity rather than move registrations to the built-in container (#37, Bonobo end
to end). Bonobo builds a `UnityContainer` in a private static method of `Global.asax.cs`, makes it MVC's resolver with
`DependencyResolver.SetResolver(new UnityDependencyResolver(container))`, and swaps MVC's filter provider for one that
calls `container.BuildUp` on each filter attribute. Its controllers, services and filters take their dependencies as
`[Dependency]` properties (18 files), not constructor parameters, so a built-in container would leave them null.
`DependencyResolver.Current.GetService<T>()` also appears in 24 files of 5 corpus apps, outside `Global.asax.cs`.

ADR 0137 moves Autofac's registrations to the host. Unity's `Unity.Microsoft.DependencyInjection` does the same for
Unity: `builder.Host.UseUnityServiceProvider(container)`. A probe app on .NET 10 (Unity.Container 5.11.11,
Unity.Microsoft.DependencyInjection 5.11.5) showed:

- With `AddControllersAsServices()`, Unity builds the controllers and sets their `[Dependency]` properties, including
  on classes nobody registered. Without it, ASP.NET Core activates controllers itself and the properties stay null.
- Types registered into the container after `builder.Build()` resolve.
- An `IFilterProvider` that copies each filter (`MemberwiseClone`), calls `container.BuildUp` on the copy and marks it
  not reusable sets `[Dependency]` properties on attribute filters and on a global filter instance.

## Decision

- **`global-asax-program`** recognises the Unity method: a parameterless static void method of the global class, called
  from `Application_Start`, that creates `new UnityContainer()` and passes it to `SetResolver(new UnityDependencyResolver(c))`.
  - `Program.cs` creates `var unityContainer = new UnityContainer();` and calls
    `builder.Host.UseUnityServiceProvider(unityContainer)` before `Build()`. It adds `.AddControllersAsServices()` and
    registers `UnityFilterBuildUp`, a filter provider the codemod writes into the project.
  - The method stays in `Global.asax.cs`, as `internal static void M(IUnityContainer c)`, without the container
    creation, `SetResolver` and the `FilterProviders` lines. `Program.cs` calls it after `Build()`, where the rest of
    `Application_Start` goes (ADR 0178).
  - `GlobalFilters.Filters.Add((T)DependencyResolver.Current.GetService<T>())` becomes `options.Filters.Add(new T())`
    when `T` is one project class with a public parameterless constructor. `UnityFilterBuildUp` fills its properties.
  - Unity.Mvc's template files are deleted: the WebActivator activator when `UnityConfig.RegisterTypes` is empty,
    `UnityConfig` when nothing else uses it. The app's own `FilterAttributeFilterProvider` subclass that calls
    `BuildUp` is also deleted when nothing else uses it. A non-empty `RegisterTypes` is left, with a note.
  - Packages: Unity.Container 5.11.11 and Unity.Abstractions 5.11.7 (the integration needs them), the `Unity`
    meta-package removed beside them, and Unity.Microsoft.DependencyInjection 5.11.5 added.
- **`dependency-resolver-current`** rewrites `DependencyResolver.Current.GetService…/GetServices…` to
  `CurrentServices.Value.GetService…`, in files that import `System.Web.Mvc` or name `System.Web.Mvc.DependencyResolver`.
  The holder is the request's services in a request, the root services outside one. `services-holder-setup` configures
  it after `Build()`, with `AddHttpContextAccessor()`. The `Microsoft.Extensions.DependencyInjection` extensions return
  null, or an empty list, for an unregistered service, as MVC's resolver did. Web API's resolver is not touched.
- Unity 4 (`Microsoft.Practices.Unity`) is not handled: the integration needs Unity 5.

## Consequences

- An app keeps its Unity registrations, `[Dependency]` properties and lifetimes as they were; only the wiring moves.
- A filter is copied once per request where it carries `[Dependency]` properties. A filter that keeps state across
  requests in its own fields no longer shares it.
- `CurrentServices` is a service locator, as `DependencyResolver.Current` was. A scoped service it returns outside a
  request comes from the root provider and lives as long as the app.
- `recipes/di-container-to-builtin.md` still covers moving to the built-in container by hand.
