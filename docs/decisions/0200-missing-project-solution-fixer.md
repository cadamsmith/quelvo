# 0200: The build → fix loop takes a missing project out of the solution (MSB3202)

Date: 2026-12-12

## Context

A solution that lists a project file that isn't there fails restore for the whole solution with MSB3202, so nothing
compiles and the eval sees one error. Chiro GAP, the only real EF6 EDMX app in the eval, stopped there: its CAS client is
a git submodule on a private server, missing from every public clone (ADR 0152). Real repositories do this with private
submodules, deleted projects and code kept elsewhere. Proposal #227 suggested a deterministic fixer; the owner scheduled
it under "Cover the common shapes" (#3, 2026-12-12).

The build → fix loop's fixers (ADR 0146) see only project files, not solutions.

## Decision

- **Solution fixers, a second kind of fixer** (`ISolutionFixer`). Same rules as project fixers: pure, idempotent, and they
  leave what they don't need to touch. They get the `.sln` and `.slnx` files at the top of the app folder, the build's
  errors, and a check of whether a project file exists, since a solution may list projects outside the app folder
  (Chiro GAP's `..\tools`). The loop runs them before the project fixers, every round.
- **`missing-project`** handles MSB3202 on a solution. It removes each listed project whose file name matches the error's
  and whose file isn't there. In a `.sln`, that means its `Project` block and every line naming its GUID: build
  configurations, its solution folder, and other projects' build order on it. In a `.slnx`, it means its `Project`
  element. Each removal is logged as a fix that names the project.
- **`ProjectReference`s to the missing project are left alone.** They then fail to compile, visibly, for a person. The
  fixer never hides a dependency, it only lets the rest of the solution build.

## Consequences

- Chiro GAP now gets past restore: 37 build errors, and 391 more behind failed projects (ADR 0199), in place of one
  MSB3202.
- It runs for customers too, in `quelvo migrate --build`. The log line says which project was taken out and why.
- A solution whose missing project has the same file name as one that's there loses only the missing one: the
  existence check decides.
