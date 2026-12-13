# 0183: Attributes are never given constructor injection

Date: 2026-12-10

## Context

Two of `ucd-purchasing`'s remaining errors needed no decision, and one of them Quelvo caused:

- **CS7036 at `[AuthenticateListView]`.** `configuration-injection` (ADR 0042) gave `AuthenticateListView :
  ActionFilterAttribute` a constructor taking `IConfiguration`. The runtime builds an attribute from its arguments, so
  every use of it then failed. `server-mappath` (ADR 0046) uses the same constructor-injection helper.
- **CS0115 at `ApplicationController.OnResultExecuted(ResultExecutedContext)`** (looked at, not changed). MVC 5's `Controller` had
  `OnResultExecuting`/`OnResultExecuted` as empty virtual methods. ASP.NET Core's `Controller` implements
  `IActionFilter` but not these.

Checked on .NET 10.0.16 in a scratch web app: a controller that implements `IResultFilter` has its methods called
around its own actions' results. The log read `action, executing, override, executed`, a subclass's override
included. MVC 5 ran the controller's own hooks as its outermost filter too.

## Decision

- **`ConstructorInjection.Plan` refuses a class whose base type's name ends in `Attribute`.**
  `configuration-injection` and `server-mappath` leave such classes.
  - `configuration-static-accessor` (ADR 0165) reads configuration through the `CurrentConfiguration` holder in any
    member of an attribute class, as it does in static code and initializers (ADR 0176). The runtime creates the
    attribute, so the holder is the only exact way in.
  - An attribute's `Server.MapPath` reads are left to `server-mappath`'s notes. In a web project
    `hosting-environment-static-accessor` only takes static code.
- **No codemod for the result overrides.** The only corpus case, `ucd-purchasing`'s `ApplicationController`,
  derives from UCDArch's `SuperController`, a package type whose own overrides the source does not show. A codemod for
  direct `Controller` subclasses was written and tested, then taken out before merging: no eval app has that shape, so
  nothing could measure it. The recipe records the .NET 10 fact for a person, and for UCDArch's own design later.

## Consequences

- **Eval against the ADR 0182 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  `ucd-purchasing` goes from 15 to 14 distinct errors: the CS7036 at `[AuthenticateListView]` is gone, and the
  attribute reads its setting through `CurrentConfiguration`. No other entry changed.
