# 0135. The CLI as a dotnet tool and the Recorder as a NuGet package

## Context

Milestone 2 (#3) asks for "Packaging and releases: the CLI as a versioned dotnet tool, the Recorder as a NuGet
package, install docs for both". Until now `quelvo` ran only from a clone (`dotnet run --project src/Quelvo.Cli`), and
the corpus copied `Quelvo.Recorder.Web.dll` out of a build. A customer, or the verification-only offer, needs
something to install.

## Decision

- **Two packages, one version.** `Quelvo.Cli` (a dotnet tool, command `quelvo`) and `Quelvo.Recorder.Web`
  (`lib/net48` only). The version is the one `<Version>` in `Directory.Build.props`. A release overrides it with
  `-p:Version=`. Every other project sets `IsPackable` false: the libraries ship inside the tool, not as packages.
- **The package ids are the project names.** `Quelvo.Cli`, not `quelvo`, so the id says what it is and leaves
  `Quelvo` free.
- **The Recorder package does not edit Web.config.** No `web.config.transform` or install.xdt: they run only for
  packages.config, and a package that switches on recording in a customer's app by being installed is the wrong
  default. The install doc shows the `modules` entry and the `Quelvo.Recorder:Directory` setting (ADR 0021).
- **The tool needs the .NET 10 SDK, with no roll-forward.** `migrate` and `eval` run `dotnet build` and the migrated
  projects target .NET 10, so a .NET 10 SDK is needed anyway. Without .NET 10 the host stops with its own clear
  message (checked on a machine with only .NET 8, 9 and 11).
- **No license metadata.** The repository is private and has no license yet. The packages carry `docs/install.md`
  as their readme.
- **CI packs both, installs the tool from the local folder outside the repo, and runs it.** The smoke test runs
  `quelvo --version`, `scan` and `migrate` on a copy of a fixture, and checks that the codemods ran (the project is
  SDK-style and `packages.config` is gone). The fixture does not build after the codemods alone. Outside the repo,
  `global.json` does not choose the SDK, as it would not for a customer. The packages are uploaded as an artifact.
- **Releases go to GitHub Packages** (the owner's choice, 2026-12-08): the account's private NuGet feed, like the
  private repository. Pushing a tag `v1.2.3` (or `v1.2.3-beta.1`) runs `.github/workflows/release.yml`. It builds and
  packs at the tag's version, checks there are exactly the two packages and that the installed tool reports that
  version, and pushes them with the workflow's own token. `RepositoryUrl` links the packages to this repository, which
  is what lets that token push them. A customer needs read access to the packages and a token with `read:packages`.
  nuget.org stays possible later, after a license decision.

## Consequences

- `dotnet pack Quelvo.slnx -c Release -o <folder>` makes exactly two packages: on 2026-12-08 the tool has 160
  assemblies under `tools/net10.0/any`, and the Recorder only `lib/net48/Quelvo.Recorder.Web.dll`. Neither carries
  fixtures, recipes or config.
- `MsBuildBootstrap` (MSBuildLocator) is not called by any command yet. When it is, the packed tool needs its own
  smoke test for loading MSBuild from the installed SDK.
- Pushing a version tag is a release. A version cannot be pushed twice, so a broken release gets a new version.
- The Recorder's production safety (overhead, a body-size setting, sampling, a kill switch) is a separate checklist
  line. The install doc says to record on a test or staging server until then.

## Date

2026-12-08
