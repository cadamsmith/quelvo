# 0083: An Autofac container in a static `App_Start` class moves too; unused MVC 5 providers are dropped; `InstancePerRequest()` becomes `InstancePerLifetimeScope()`

Date: 2026-12-07

## Context

ADR 0079 moves an Autofac container built by a method of the `Global.asax.cs` class. The baseline from ADR 0082 shows
the shape it does not cover in four synthetic entries (`template-family`): `Application_Start` calls
`AutofacConfig.Register()`, a static class in `App_Start/AutofacConfig.cs`. On the two entries that restore
(`fenwick-training`, `fenwick-visitors`), the file fails on `using Autofac.Integration.Mvc`. Three more things in that
method would stop ADR 0079's rules anyway:

- `RegisterModelBinders(typeof(MvcApplication).Assembly)`, `RegisterModelBinderProvider()` and `RegisterFilterProvider()`.
  ADR 0079 leaves any container that calls them. In these apps they have nothing to do: there are no model binders,
  and no filter is registered with Autofac or has a property to inject.
- `RegisterType<...>().InstancePerRequest()`. ADR 0079 notes it only outside the moved code, so a moved registration
  kept `InstancePerRequest()` with no note. In the generated `Program.cs`, it throws when that service is resolved:
  ASP.NET Core's request scopes are not tagged `AutofacWebRequest`.
- `Session_Start` reads `User`, which ADR 0080 does not translate. It is left out of this change: in both apps
  `Application_Start` keeps bundles that cannot be translated, and `training` keeps `AreaRegistration`. So the global
  class cannot become a static class yet, and translating `User` would change nothing measurable.

## Decision

- **A static class's container method is followed.** It is followed when all of these hold:
  - the call is a statement `Type.Method();` in `Application_Start`;
  - `Type` is one non-partial static class in the project, in a file other than `Global.asax.cs`;
  - `Method` is its only method of that name, parameterless, and builds a `ContainerBuilder`;
  - nothing else in the project calls it.

  The container then moves as in ADR 0079, from that method. Checks for "uses another member" cover that class's
  members too. Usings come from that file, and notes name it.
  - **The file.** It is deleted when that class is its only type and the method its only member. Otherwise only the
    method is removed, and the file loses usings of gone namespaces that nothing needs any more.
- **MVC 5 provider registrations with nothing to do are dropped, with a note listing them:**
  - `RegisterModelBinders(x)`, when `x` is `typeof(<global class>).Assembly` or `Assembly.GetExecutingAssembly()` and
    nothing in the project or its referenced projects implements `IModelBinder`, derives from `DefaultModelBinder` or
    carries `[ModelBinderType]`;
  - `RegisterModelBinderProvider()` under the same condition, and with no `AsModelBinderForTypes` call;
  - `RegisterFilterProvider()`, when no `As...Filter...` registration exists and no attribute class has a public
    settable property whose type is registered in the container or is named like an interface (`I` and a capital).

  Property injection into filter attributes has no ASP.NET Core counterpart, so a missed one would be a silent null at
  run time: the rule errs towards leaving the container. A provider with something chained to it, any other
  argument, and the Web API providers still leave the container, as in ADR 0079.
- **`InstancePerRequest()` and `InstancePerApiRequest()` without arguments become `InstancePerLifetimeScope()` in the moved
  registrations.** Each ASP.NET Core request has its own lifetime scope, which is what Autofac documents for this
  migration. With arguments (an extra tag), the container is left. Outside the moved code (modules), the note stays.
  This also fixes ADR 0079's silent case.

## Consequences

- `quelvo eval --baseline`: 0 regressions; `fenwick-training` 12 → 11 errors and `fenwick-visitors` 7 → 6, the
  `Autofac.Integration` error in `AutofacConfig.cs` gone, nothing new. The baseline is regenerated with it.
  `fenwick-assets` and `fenwick-permits` have the same shape and are migrated the same way, but stay hidden behind
  `NU1101` (ADR 0082).
- The wide tier passes on NuGetGallery, synthetic and eShopModernizing. eShopModernizing's counts are unchanged.
  Synthetic has 4 more `global-asax-program` notes, one listing the dropped providers per `template-family` app.
  Synthetic also has 4 fewer files for later steps, the deleted `AutofacConfig.cs` files.
- `Global.asax.cs` in those apps still holds bundles, areas and `Session_Start`, so `HttpApplication` stays. `User` in
  `Session_Start` and the bundles that match no file are the next blockers there.
- Not covered still: a container built inline in `Application_Start` (`static-context-app`).
