# 0174: WCF clients come into scope now; WCF services later, through CoreWCF

Date: 2026-12-10

## Context

ADR 0004 and CLAUDE.md keep WCF out of scope, and ADR 0140 only sizes it. WCF does two different jobs, and they cost
very different amounts:

- **Making calls (client).** The app calls another system's SOAP service through a proxy class that "Add Service
  Reference" generated (`Service References/<Name>/Reference.cs`, deriving from `ClientBase<T>`). .NET 10 still has
  the WCF client as packages (`System.ServiceModel.Http`, `System.ServiceModel.Primitives`, `System.ServiceModel.NetTcp`).
  It reads no config files.
- **Answering calls (server).** The app hosts services (`.svc` files, `ServiceHost`). ASP.NET Core has no server-side
  WCF. CoreWCF, a community port, can host the same contracts.

In the eval (baseline of ADR 0172):

- **`ucd-purchasing`:** 207 of its 208 distinct errors are CS0234 for `System.ServiceModel` types. All are in three
  generated client proxies in `Purchasing.WS`. Its code makes each client with a binding and an address in code
  (`new XClient(binding, endpointAddress)`), not from config.
- **`chiro-gap`:** hosts 7 `.svc` services (basicHttp, wsHttp and netMsmq bindings), and its MVC app calls them through
  its own helper. The build stops on a missing submodule before any of that code, so none of it is measured.
- **`blogengine-net`:** its "Service Reference" is WCF Data Services (OData, `System.Data.Services.Client`), not SOAP.

Checked on .NET 10 (SDK 10.0.405) with a scratch project holding `ucd-purchasing`'s three `Reference.cs` files and a
`System.ServiceModel.Http` 10.1.0 reference:

- 24 errors are left, all CS1503: the generated constructors that pass an endpoint configuration name to `ClientBase<T>`,
  which .NET 10's client doesn't have.
- With those constructors removed, the project builds with 0 errors and 0 warnings.
- The generated parameterless constructor compiles, but creating the proxy throws
  `System.PlatformNotSupportedException: Configuration files are not supported.`

On nuget.org on 2026-12-10, `System.ServiceModel.Http`, `.Primitives` and `.NetTcp` 10.1.0 have a `net10.0` build, with
no deprecation and no known vulnerability. Their versions don't follow the runtime's 10.0.x patches (ADR 0169).

## Decision

Decided by the owner, in two rounds of questions:

- **Clients are in Milestone 2's scope now.** CLAUDE.md's scope line gets that exception.
- **Servers come later, maybe.** When they do, a migrated service keeps its SOAP contract through CoreWCF, so callers
  don't change and replay can compare old and new answers. A `proposed` issue holds that work (#257).
- **Endpoint settings move to `appsettings.json`**, as other settings do (ADR 0047), so each environment keeps its own
  address. **That codemod waits until an eval app needs it** (the owner's call, after this change was measured). The
  only app that reads endpoints from config, Chiro GAP (`new ChannelFactory<I>(name)`, endpoints keyed by contract, a
  custom inspector behavior), stops before that code, so a codemod now could not be checked on a real run. Until
  then the recipe says how to give a call site a binding and an address by hand.
- **Replay stubs learn to tell WCF operations apart** by their `SOAPAction`, since every operation of a service posts
  to the same address. That also comes in its own change.

This change:

- **`namespace-packages` lists `System.ServiceModel` → `System.ServiceModel.Http` 10.1.0**, which brings Primitives.
  - `NamespacePackage` gains `Except`: namespaces below the listed one that its package doesn't bring. For WCF that is
    `Syndication` (its own package, which `forwarded-type-package` adds) and the server-side `Web`, `Activation`,
    `Routing` and `Discovery`.
  - Only whole names count as a use now. `System.ServiceModel.Syndication.SyndicationFeed` used to contain the name
    `System.ServiceModel` as a part, and would have counted. The existing entries match the same code as before.
  - `global::` before a name is ignored.
  - A project that hosts services gets the package too. Its contracts (`[ServiceContract]`, `[OperationContract]`) then
    compile, and its hosting (`ServiceHost`, `.svc`) still doesn't. QV2020 and QV3006 still report it.
- **A new codemod, `wcf-client-config-constructors`,** runs right after `namespace-packages`. In a class whose first
  base type is `ClientBase<T>` (simple, qualified or `global::`), it removes:
  - the parameterless constructor with an empty body and no initializer, which compiles and throws at run time;
  - each constructor whose first parameter is a `string` passed on as `base(...)`'s first argument (the endpoint
    configuration name).
  - It keeps the `(Binding, EndpointAddress)` constructor, the operations, and any constructor that does more.
  - A call site that used a removed constructor stops compiling, on purpose: it would have failed at run time. It
    needs a binding and an address, as the recipe describes.
- **A new recipe, `wcf-clients`.** The `wcf-to-corewcf` placeholder stays for the server side.

## Consequences

- **Eval against the ADR 0173 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 208 to 5 distinct errors. All 207 `System.ServiceModel` errors are gone.
  - Two errors are new: CS0103 for `ConfigurationManager` in `Purchasing.WS`'s `FinancialRoleSystemService.cs` and
    `FinancialSystemService.cs`, where field initializers read `AppSettings`. They were there before, hidden behind the
    proxies' errors.
  - Errors gone and errors added at the same stage count as "same", not "better" (ADR 0082), so the comparator
    prints `ucd-purchasing: same`.
  - No other entry's errors moved. Three take more steps, because the new steps change them: `ucd-crp` 28 → 30 (a
    hand-written proxy in `CRP.Mvc` gets the package and loses its config constructors), `yafnet-v2` 21 → 22
    (`System.ServiceModel.Security` in the web project), `chiro-gap` 19 → 20 (its contracts). Each still stops where
    it did.
- WCF Data Services (OData) clients are not WCF and are not covered here.
- Projects that call over `netTcpBinding` need `System.ServiceModel.NetTcp` as well. No eval app does, so it isn't
  added. A CS0246 for `NetTcpBinding` will show it.
- A WCF server project now compiles its contracts but not its hosting. The scan's High findings stay; nothing claims
  the service is migrated.
