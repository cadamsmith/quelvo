# 0073: The migration plan orders projects by their project references

Date: 2026-12-06

## Context

`Orchestrator.Plan` listed projects in inventory order (by path), so a web app could come before the class library it
references, and the build → fix → test loop would migrate a project before its dependencies were on net10.0. Milestone 2
(#3) asks the analysis to order projects by dependencies and the plan to use that order. The scan did not record
`<ProjectReference>` items at all.

## Decision

- **The scan records each project's `<ProjectReference>` items** as `ProjectInfo.ProjectReferences`: paths relative
  to the scanned root with forward slashes, in file order, duplicates dropped (case ignored). Legacy backslash paths are
  resolved against the project's folder. A path that uses an MSBuild property (`$(SolutionDir)...`) cannot be resolved
  without evaluating MSBuild and is kept as written. The property defaults to empty, so older scan JSON still reads.
- **Only references to projects in the scan count for ordering.** A reference outside the scanned root, or one that is
  unresolved, is ignored: scanning one folder of a larger solution still gives a plan. Paths match with case ignored,
  as on Windows.
- **Order:** a project is ready when every project it reaches, directly or through others, is already placed or is in
  a cycle with it. The earliest ready project in inventory order goes next. Without cycles this is leaf libraries first,
  with ties kept in inventory order, so the same scan always gives the same plan. Sorting a sorted list changes nothing.
- **Cycles:** MSBuild refuses a reference cycle, but a legacy repo can still have one (a stale reference, a project not
  in any solution). The plan does not fail. A cycle starts with its earliest project once everything the cycle
  references outside itself is placed, and projects that depend on the cycle come after all of it. The scan reports
  each cycle as `QV0003` (Medium), naming its members, on its first project.
- The ordering lives in `Quelvo.Core` (`ProjectOrder`), so analysis (the cycle finding) and the agent (the plan) share
  one implementation.

## Consequences

- Plans for multi-project solutions now put class libraries before the apps that use them. The LegacyShop fixture
  already sorted that way by path; the unit tests cover inventories where path order is wrong.
- Package references and assembly `<Reference HintPath>` to another project's build output are not used for ordering.
  A solution wired that way still plans in path order for those projects.
- References through MSBuild properties are not resolved; that needs MSBuild evaluation, which the scan avoids.
