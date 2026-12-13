# 0137. Scan rules for DI container web integration packages

## Context

Milestone 2 (#3) asks for "more package rules and legacy patterns from `docs/migration-knowledge.md`". That page lists
DI containers (Unity, Ninject, Autofac) as a migration shape, but `quelvo scan` flagged only `Unity.Mvc5` (QV1002, High).
Most corpus apps use Autofac, and the scan said nothing about it.

What does not run on modern .NET is each container's web integration, not the container itself. nuget.org's latest
versions, checked 2026-12-09:

- Framework only: `Ninject.MVC5`, `Ninject.Web`, `Ninject.Web.Common.WebHost`, `Ninject.Web.WebApi` and
  `Ninject.Web.WebApi.WebHost` (.NET Framework 4.5); `Autofac.Mvc5`, `Autofac.WebApi2`, `Autofac.Mvc5.Owin`,
  `Autofac.WebApi2.Owin`, `Autofac.Owin` and `Autofac.Web` (.NET Framework 4.8.1).
- Modern .NET: `Autofac` (netstandard2.0, net8.0, net10.0), `Autofac.Extensions.DependencyInjection` (the same),
  `Ninject` (netstandard), and `Ninject.Web.Common` (it also targets netstandard2.0).

## Decision

Two package rules, one finding per project, published to the site's rules file like every package rule (ADR 0056):

| Rule | Severity | Packages | Advice |
| --- | --- | --- | --- |
| QV1012 | Medium | `Ninject.MVC5`, `Ninject.MVC3`, `Ninject.Web`, `Ninject.Web.Common.WebHost`, `Ninject.Web.WebApi`, `Ninject.Web.WebApi.WebHost` | registrations move to built-in DI |
| QV1013 | Low | `Autofac.Mvc5`, `Autofac.WebApi2`, `Autofac.Mvc5.Owin`, `Autofac.WebApi2.Owin`, `Autofac.Owin`, `Autofac.Web` | keep the container through `Autofac.Extensions.DependencyInjection` |

- **Only the integration packages are matched.** A library that references just `Autofac` or `Ninject` needs no change.
  `Ninject.Web.Common` is left out because it targets netstandard2.0 too; an app that uses it on the web also has
  `Ninject.Web.Common.WebHost` or `Ninject.MVC5`.
- **`Ninject.MVC3` is included**: its last version (3.2.1) predates the framework metadata nuget.org now shows, but
  it is built on MVC's `IDependencyResolver`, which ASP.NET Core does not have.
- **Autofac is Low,** because keeping the container is the cheaper path (migration-knowledge "Seen in practice",
  `recipes/di-container-to-builtin.md`), and `global-asax-program` already moves common container setups
  (ADR 0079, 0083, 0119). **Ninject is Medium**: Ninject publishes no ASP.NET Core integration, so its registrations
  are rewritten for built-in DI. That is the same work as Unity, but Unity.Mvc5 stays High because Unity resolves
  unregistered concrete types and the built-in container does not.

## Consequences

- Corpus (quelvo-corpus 67e2822): QV1013 fires on 1 NuGet Gallery project, 3 eShopModernizing projects and 5
  synthetic projects, all on `Autofac.Mvc5` or `Autofac.WebApi2`. `eShopPorted`, already on
  `Autofac.Extensions.DependencyInjection`, gets no finding. No corpus app uses Ninject, so QV1012 is checked only on
  the `DiContainers` fixture.
- Existing findings on the corpus are unchanged. The eval runner does not score scan findings.
- `docs/blocker-scan/rules.json` gains both rules; quelvo-site needs the new copy.
- Still not covered from migration-knowledge: Windows-only APIs (registry, event log, WMI, COM), WCF hosting, ASMX,
  Remoting, `AppDomain.CreateDomain`, MSMQ and Workflow. These come next as code-pattern and file rules.

## Date

2026-12-09
