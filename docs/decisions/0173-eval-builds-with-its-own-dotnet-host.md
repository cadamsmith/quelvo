# 0173: The eval and migrate --build run dotnet from the host Quelvo runs on, not from PATH

Date: 2026-12-10

## Context

A full eval run on 2026-12-10 reported a regression with no code change behind it: `synthetic-static-context` "got to a
clean build, was passing tests; no tests ran, 22 did before". `main` gave the same result. The baseline, generated
earlier the same day, had 22 of 22.

What was found:

- `DotnetBuilder` started `dotnet` by name. On Unix, .NET's `Process.Start` looks for a name in the running
  executable's folder, then the current folder, then `PATH`.
- On this machine the first `dotnet` on `PATH` is `/opt/homebrew/bin/dotnet`, a link to `/usr/local/share/dotnet`.
  That install has SDKs 8.0.401, 9.0.203 and 11.0.100, and no 10.0.4xx. The .NET 10 SDK the repo uses (10.0.405) is in
  `~/.dotnet`.
- Run as `~/.dotnet/dotnet quelvo.dll`, the running executable is `~/.dotnet/dotnet`, so the builds used 10.0.405,
  and 22 of 22 tests ran.
- Run through `dotnet run` (or an installed tool), the CLI starts through its native launcher in `bin/`. There is no
  `dotnet` next to it, so the builds used the `PATH` one. Its `dotnet test` crashed in vstest
  (`NullReferenceException` in `DotnetTestHostManager.GetTestHostPath`), wrote a TRX with 0 tests, and exited.
- Checked and ruled out: the build arguments, `launchSettings.json` (there is none), the MSBuild server, and the three
  environment variables `dotnet run` adds (`DOTNET_ROOT_ARM64`, `MSBUILDFAILONDRIVEENUMERATINGWILDCARD`,
  `_MSBUILDTLENABLED`).

## Decision

`DotnetBuilder` starts the `dotnet` host Quelvo itself runs on:

1. the running process, when it is `dotnet` (`dotnet quelvo.dll`);
2. otherwise `DOTNET_ROOT_<ARCH>`, then `DOTNET_ROOT`, when that folder has a `dotnet`. The native launcher sets these
   to where it found the runtime;
3. otherwise `dotnet` from `PATH`, as before.

This covers `quelvo eval` and `quelvo migrate --build`, since both build through `DotnetBuilder`.

## Consequences

- Rerun under `dotnet run` with the fix: `synthetic-static-context` 22/22 again. The full eval against the ADR 0172 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new, so the
  baseline is unchanged.
- An app's own `global.json` still picks the SDK, from among those that host has, as before.
- A customer who runs the installed tool gets builds from the .NET they run Quelvo with. Before, it was whatever
  `PATH` held, which could be a different major version.
