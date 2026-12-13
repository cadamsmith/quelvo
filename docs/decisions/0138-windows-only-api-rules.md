# 0138. Scan rules for Windows-only APIs: registry, event log, WMI and COM

## Context

Milestone 2 (#3) asks for "more package rules and legacy patterns from `docs/migration-knowledge.md`". That page lists
Windows-only APIs (registry, COM interop, WMI, event log), and ADR 0137 named them as the next slice. `quelvo scan`
flagged none of them.

None of these is removed from modern .NET. Each runs on .NET 10 when the app is hosted on Windows and fails elsewhere.
Checked on macOS with the .NET 10.0.405 SDK, 2026-12-09:

- `Microsoft.Win32.Registry` is in the .NET 10 reference pack. Off Windows, `Registry.CurrentUser`, `LocalMachine`,
  `ClassesRoot` and `Users` are null, so the failure is a `NullReferenceException` later; `Registry.GetValue`,
  `Registry.SetValue` and `RegistryKey.OpenBaseKey` throw `PlatformNotSupportedException` ("Registry is not supported
  on this platform").
- `EventLog.WriteEntry` (package `System.Diagnostics.EventLog` 10.0.0) and `ManagementObjectSearcher` (package
  `System.Management` 10.0.0) throw `PlatformNotSupportedException`.
- `Type.GetTypeFromProgID` returns null, and `Marshal.ReleaseComObject` and `FinalReleaseComObject` throw
  `PlatformNotSupportedException` ("COM Interop is not supported on this platform").
- All the calls above get CA1416 warnings ("only supported on: 'windows'") in a project that targets `net10.0`.
  Targeting `net10.0-windows` instead, the registry and COM calls built with no CA1416 warning.
- An SDK-style project with a `<COMReference>` fails `dotnet build` with: "error MSB4803: The task
  "ResolveComReference" is not supported on the .NET Core version of MSBuild. Please use the .NET Framework version of
  MSBuild."

## Decision

Four code-pattern rules in `LegacyPatternAnalyzer` (Roslyn syntax, counted per project) and one project-file rule:

| Rule | Severity | Matches |
| --- | --- | --- |
| QV0004 | High | `<COMReference>` items in the project file; the location is the first one's `Include` |
| QV2016 | Medium | `Registry.LocalMachine` and the other root keys, `Registry.GetValue`/`SetValue`, `RegistryKey.OpenBaseKey`/`OpenRemoteBaseKey`/`FromHandle` |
| QV2017 | Low | `new EventLog(...)` and `EventLog`'s statics (`WriteEntry`, `SourceExists`, `CreateEventSource`, ...) |
| QV2018 | Medium | `new` of `ManagementObjectSearcher`, `ManagementObject`, `ManagementClass`, `ManagementScope`, `ManagementEventWatcher` |
| QV2019 | Medium | `[ComImport]`, `Type.GetTypeFromProgID`/`GetTypeFromCLSID`, `Marshal.ReleaseComObject`/`FinalReleaseComObject` |

- **Fixed severities; the platform goes in the advice.** The scan has no input saying whether the app will be hosted on
  Linux or Windows, and adding one is more than this slice needs. Each message says what fails off Windows and names
  both paths: replace the API for Linux hosting, or stay on Windows and target `net10.0-windows`.
- **Event log is Low** because `ILogger` replaces it directly and the EventLog logging provider keeps writing to the
  event log on Windows. **COM references are High** because the build stops, which is worse than a run-time failure.
- **Specific members only, matched by syntax.** StructureMap and Lamar have a `Registry` base class for container
  setup, so a bare `Registry` identifier is not matched. Instance calls on an `EventLog` variable are not counted
  again: its creation already was.
- **A `<Reference Include="System.Management" />` alone is not flagged.** eShopModernizing has one and never uses WMI.
- **QV0004 lives in `ProjectInventoryAnalyzer`,** which already reads project files; it is not a package rule, so it
  is not published to the site's rules file (ADR 0056).

## Consequences

- Corpus (quelvo-corpus 67e2822): no corpus app uses these APIs, so all five rules are checked only on the
  `WindowsApis` fixture. The findings on eShopModernizing, NuGet Gallery and the synthetic apps are the same as on main.
- `docs/blocker-scan/rules.json` does not change: it holds package and `Web.config` rules only.
- Syntax-only matching misses a `using static Microsoft.Win32.Registry`, an alias, and a method called through a
  variable of type `RegistryKey` obtained some other way. The common shapes are the static entry points matched here.
- Still not covered from migration-knowledge: UNC paths, WCF hosting, ASMX, Remoting, `AppDomain.CreateDomain`, MSMQ
  and Workflow, and the rough effort estimate.

## Date

2026-12-09
