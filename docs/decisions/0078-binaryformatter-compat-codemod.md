# 0078: A codemod keeps BinaryFormatter working, and project snapshots see the projects they reference

Date: 2026-12-06

## Context

`quelvo eval` on eShop MVC stopped at its first project: `eShopLegacy.Utilities` calls `BinaryFormatter`, which is
`SYSLIB0011` (an error) on .NET 10, so the build never reached the web app. The 7 errors measured by hand in
`src/eShopLegacyMVC`, with `SYSLIB0011` suppressed (issue #3, status comments for PR #134), were invisible to the eval,
which reported 2.

ADR 0014 already decided what a migration does with a `BinaryFormatter` payload: keep it, through Microsoft's
`System.Runtime.Serialization.Formatters` package, with `EnableUnsafeBinaryFormatterSerialization=true` in the app, and
suppress `SYSLIB0011` only in the project that calls it. The eShop hand migration did exactly that. Two parts of it do
not fit a codemod that sees one project folder (ADR 0017):

- **The switch belongs in the app**, not the library that calls `BinaryFormatter`: it is written into the app's
  `runtimeconfig.json`. In eShop the app (`src/eShopLegacyMVC`) and the library are sibling folders. Without the switch
  the build passes and `/api/files` answers 500 with `NotSupportedException` (ADR 0014): a "compiles but broken" result
  that the eval, which does not run replay yet, would not see.
- **Deleting unused deserialization** (ADR 0014: "removed if nothing calls it") needs to know every caller of a public
  method, which can be in any project.

## Decision

- **`ProjectSnapshot.References`**: the pipeline gives each project read-only snapshots of the projects its
  `<ProjectReference>` items name, where they are in the tree. Direct references only; an `Include` using an MSBuild
  property (`$(SolutionDir)`) is not followed; a path that matches only ignoring case is used when exactly one project
  matches. It defaults to empty, so existing codemods and tests are unchanged. This amends ADR 0017: a project codemod
  may now read other projects, still changing only its own.
- **`binary-formatter-compat`**, a project codemod run right after `tfm-bump`, on SDK-style projects with one
  `TargetFramework` of `net9.0` or later:
  - A project whose own C# code names `BinaryFormatter` (comments, strings and `using` directives do not count) gets
    `SYSLIB0011` in its unconditioned `NoWarn`, and in any other `NoWarn` that replaces the list instead of extending
    `$(NoWarn)`, since that one wins in its configuration. It also gets a `PackageReference` to
    `System.Runtime.Serialization.Formatters` 10.0.15, the release ADR 0014 checked at run time, unless the project
    already names the package. The package flows to referencing projects, so they get no reference of their own.
  - An app (Web SDK, or `OutputType` `Exe`/`WinExe`) that names `BinaryFormatter` or directly references a project
    that does gets `EnableUnsafeBinaryFormatterSerialization=true`. An app that sets it to anything else is left alone
    with a note.
  - **Nothing is deleted.** Each `Deserialize`/`UnsafeDeserialize` call in a file that names `BinaryFormatter` gets a
    note pointing at ADR 0014's rule. A library also gets a note that apps outside its direct referrers, including test
    projects, need the switch, and a note that the package is legacy, for the report.

## Consequences

- eShop MVC in `quelvo eval`: from 2 errors (`SYSLIB0011` x2, build stopped at `eShopLegacy.Utilities`) to 7
  (`CS0234` x6, `CS0246` x1), all in `src/eShopLegacyMVC`: the eval now sees what was measured by hand. Both apps
  that reference the library, `src/eShopLegacyMVC` and upstream's partial port `eShopPorted`, get the switch.
- `DeserializeBinary` stays in eShop's `Serializing.cs`, with a note. The hand migration deleted it; a later
  solution-wide step (or the agent) can, once callers across projects can be checked.
- Not covered: a referenced library that stays on `netstandard2.0` or .NET Framework (`tfm-bump` leaves it) gets no
  package, while the app gets the switch, so the app throws `PlatformNotSupportedException`; test projects (`Microsoft.NET.Test.Sdk`) are not treated as apps; transitive references (an app → a
  library → the library that uses `BinaryFormatter`) do not get the switch; central package management would reject the
  `Version` attribute. Each would show as a run-time `NotSupportedException` or a restore error, not silently.
- The payload bytes are not checked by the codemod. The recipe's `List<T>`/`ToList()` gotcha still applies; replay
  compares the bodies.
