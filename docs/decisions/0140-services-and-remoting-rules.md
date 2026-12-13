# 0140. Scan rules for services and remoting: WCF hosting, ASMX, Remoting, AppDomains, MSMQ and Workflow

## Context

Milestone 2 (#3) asks for "more package rules and legacy patterns from `docs/migration-knowledge.md`". After ADR 0138
(Windows-only APIs), the page's "Services and remoting" and "Other" lines were still not scanned: WCF, ASMX, Remoting,
AppDomains, MSMQ and Windows Workflow Foundation.

Checked with the .NET 10.0.405 SDK, 2026-12-09:

- `System.Runtime.Remoting.RemotingConfiguration`, `System.ServiceModel.ServiceHost`, `System.Messaging` and
  `System.Activities` do not exist: each fails to build with CS0234.
- `AppDomain.CreateDomain` throws `PlatformNotSupportedException` ("Secondary AppDomains are not supported on this
  platform").

From nuget.org, the same day (quoted from each package's description):

- `CoreWCF.Http` 1.9.2 (netstandard2.0): "a port of the service side of Windows Communication Foundation (WCF) to .NET Core".
- `MSMQ.Messaging` 1.0.4 (netstandard2.0): "A drop in replacement for System.Messaging for use in .NET Core".
- `UiPath.Workflow` 6.0.3 (net6.0): "Unofficial port of the Windows Workflow Foundation (WF) to .NET 6".

The corpus has two traps. NuGet Gallery has its own `MessageQueue` class (`MessageQueue.Enable(...)`), and a
`<system.serviceModel>` section that holds only Service Bus extensions, with no services. The synthetic Web Forms app
has a `[WebMethod]` page method, which is not ASMX.

## Decision

| Rule | Severity | Matches |
| --- | --- | --- |
| QV2020 | High | `new ServiceHost(...)` (`System.ServiceModel`) and `new WebServiceHost(...)` (`System.ServiceModel.Web`) |
| QV2021 | High | `RemotingConfiguration.`, `RemotingServices.` and `ChannelServices.` calls |
| QV2022 | High | `AppDomain.CreateDomain` |
| QV2023 | Medium | `MessageQueue` created or called, from `System.Messaging` |
| QV2024 | High | `WorkflowInvoker`, `WorkflowApplication` and `WorkflowServiceHost` created or called, and classes deriving from `CodeActivity`, `AsyncCodeActivity` or `NativeActivity` (generic or not), from `System.Activities` |
| QV3006 | High | `.svc` files |
| QV3007 | High | `.asmx` files |

- **Names that apps also use count only with their namespace.** `MessageQueue`, `ServiceHost`, `WebServiceHost`,
  the Workflow runners and the activity base classes match only when the file imports the framework namespace with a
  `using` directive or writes the name out in full. Remoting's types and `AppDomain.CreateDomain` are distinctive
  without the gate. Global usings declared in another file are not seen.
- **Every `.svc` and `.asmx` file counts,** with or without code-behind: the service class may live in `App_Code` or
  another project.
- **MSMQ is Medium,** like ADR 0138's Windows-only APIs: a package says it replaces System.Messaging, and it runs where
  MSMQ does, which is Windows only. The others are High: none has an in-place path on modern .NET.
- **Messages claim only what was measured or what the package says about itself.** They do not say CoreWCF can serve
  an ASMX contract; that was not checked. No recipe covers these yet, and the messages say so rather than point at the
  `wcf-to-corewcf` placeholder.
- **Scope:** these rules size WCF and the rest; they do not migrate it. M1 scope (CLAUDE.md) still says no WCF work.

## Consequences

- Corpus (quelvo-corpus 67e2822): one new finding. QV3007 fires on the synthetic Web Forms app's
  `Services/TicketLookup.asmx`. Every other finding on eShopModernizing (31), NuGet Gallery (34) and the synthetic apps
  (93, now 94) is unchanged. NuGet Gallery's `MessageQueue`, its syndication code and the synthetic page method get no
  finding. The other new rules are checked only on the `ServicesRemoting` fixture.
- `docs/blocker-scan/rules.json` does not change: no package or `Web.config` rule was added.
- Not covered: file-less WCF activation (`serviceActivations` in `Web.config`), WCF and ASMX clients
  (`SoapHttpClientProtocol`, service references), Web Forms page methods, and `.xamlx` workflow services. UNC paths
  and the rough effort estimate remain on this checklist line.

## Date

2026-12-09
