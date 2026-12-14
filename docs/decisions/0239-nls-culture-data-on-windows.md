# 0239: Migrated apps use Windows' own culture data (NLS), as .NET Framework did

Date: 2026-12-14

## Context

Bonobo Git Server's replay (#37) showed 49 differences on its Settings page, which lists every culture by its
display name. The legacy app on .NET Framework reads culture data from Windows (NLS): "Arabic (U.A.E.)",
"Mapudungun (Chile)". On Windows, .NET 5 and later read it from ICU instead: "Arabic (United Arab Emirates)",
"Mapuche (Chile)", and a slightly different list of cultures. The same switch can change string comparison and sort
order, and some date and number formats. A user would see these differences, and so would code that sorts or compares
with the current culture.

There are two real choices. One is to accept the differences app by app, since ICU is .NET's default and has fuller
data. The other is to keep NLS on Windows, which .NET supports with the documented
`System.Globalization.UseNls` runtime switch.

## Decision

- A new codemod, `nls-globalization`, runs after `tfm-bump`. It adds
  `<RuntimeHostConfigurationOption Include="System.Globalization.UseNls" Value="true" />`, with a comment, to every
  SDK-style project on .NET 5 or later that runs: the Web SDK, `Exe`/`WinExe`, or a test project (a test framework
  package). A library takes the setting of the app that runs it.
- A project that already sets `UseNls` or `InvariantGlobalization` is left alone.
- Fidelity comes first, as for TempData in session and the antiforgery behaviour (ADR 0130). A team that wants ICU
  deletes one line.

## Consequences

- On Windows, a migrated app's culture names, sorting and formats match the legacy app's.
- Off Windows there is no NLS, and the runtime ignores the switch. This was checked with a console app on macOS:
  `UseNls` lands in `runtimeconfig.json`, and the app still prints ICU's "Arabic (United Arab Emirates)". Linux and
  macOS hosts keep ICU's data, so a migrated app moved off Windows can still differ there.
- Microsoft describes `UseNls` as a compatibility switch. If a future .NET drops NLS, migrated apps fall back to ICU.
- Every migrated web, console and test project gains a three-line item group.
- Eval: no changes against the baseline (0 regressions, 0 better). The eval runs on macOS, where the switch does
  nothing; Bonobo's Windows replay in quelvo-corpus is where it shows.
