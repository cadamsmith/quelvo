# 0119: An Autofac container built in Application_Start itself

Date: 2026-12-07

## Context

This is static-context slice 3 (ADR 0118). static-context's `Application_Start` builds its Autofac container in its
own body:

```csharp
var builder = new ContainerBuilder();
builder.RegisterControllers(typeof(MvcApplication).Assembly);
builder.RegisterType<BookingsEntities>().AsSelf().InstancePerRequest();
builder.RegisterType<BookingService>().As<IBookingService>().InstancePerRequest();
DependencyResolver.SetResolver(new AutofacDependencyResolver(builder.Build()));
```

`global-asax-program` moves a container only when it is built in a method that `Application_Start` calls: a method of
the global class (ADR 0079) or of a static `App_Start` class (ADR 0083). So it left these five statements, with a
note.
- The global class could not become static (ADRs 0080, 0116), and kept `HttpApplication`: 2 eval errors (that and
  `Autofac.Integration.Mvc`).
- Its `Session_Start` and `Application_Error` already translate.

## Decision

- **When `Application_Start` calls no container method**, `global-asax-program` looks in its body for a
  `var b = new ContainerBuilder();`. It reads the statements from there through the last one that names `b`, or a local
  set from it (the container, a resolver), as if they were the body of a container method.
  - The same rules as ADR 0079 apply: controller registrations are dropped, `InstancePerRequest` becomes
    `InstancePerLifetimeScope`, the resolver is dropped, and MVC 5-only integrations are refused.
  - The statements leave `Application_Start`, and the registrations go into `ConfigureContainer` in `Program.cs`, with
    `// Was Application_Start() in Global.asax.cs`.
- **A statement in between that is not part of the setup** (a route, a filter) leaves the whole container, with a note
  naming the line: "it runs between the container's statements". Moving the container would change what runs before
  that statement.
- **The `InstancePerRequest` note** no longer names calls that were moved, which the codemod already rewrote. It used
  to skip only calls in moved members. It now also skips moved `Application_Start` statements, and compares spans only
  within `Global.asax.cs`.

## Consequences

- `quelvo eval --baseline` against the ADR 0118 baseline: 0 regressions and 1 better. static-context goes from 20
  errors to 18: `HttpApplication` and `Autofac.Integration` are gone. The corpus total goes from 174 to 172, and the
  baseline is regenerated.
- static-context's `Global.asax.cs` is now the static class with the `Session_Start` and `Application_Error`
  middleware. Program.cs has the container, and `app.Use(MvcApplication.Application_Error)` first.
- The unmasked static-context build (same hand stubs as in ADR 0117, now without the `Global.asax.cs` one) stays at 22
  errors. The global class compiles, and those errors are not in that count.
- Wide tier, synthetic tree:
  - `global-asax-program` notes rise by 1, alone and in the pipeline (38 to 39, 31 to 32). static-context loses the
    "still holds" note and gains the `Session_Start` and `Application_Error` notes.
  - In the pipeline, `gone-namespace-usings` applies to one project fewer (6 to 5), because `global-asax-program` now
    drops static-context's `Autofac.Integration.Mvc` using itself.
  - Every other count is unchanged in all three trees, and all pass.
- There is no runtime check of the container yet: static-context does not build. The moved registrations have the
  shape ADR 0079 checked at run time.
