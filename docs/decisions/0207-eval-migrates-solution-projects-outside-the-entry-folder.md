# 0207: The eval migrates the solution's projects outside the entry's folder

Date: 2026-12-12

## Context

ADR 0084 lets an eval entry check out support paths next to its folder, while the codemods read and write only the
entry's folder. Chiro GAP's solution (`Chiro-Gap/Solution/Cg2Solution.sln`) lists four projects under
`Chiro-Gap/tools`, a support path. The build built them as they were: old-style, `v4.5`. Three failed with MSB3644
("reference assemblies for .NETFramework,Version=v4.5 were not found"): `Chiro.Ad.ServiceContracts` (17 projects
behind it), `Chiro.Kip.ServiceContracts` (10) and `Chiro.Cdf.Mailer` (2).

A customer would migrate the repository that holds the solution, and every project it builds would be converted.
`quelvo migrate` converts the folder it is pointed at. Of the eval's entries, only Chiro has a solution that reaches
outside its folder.

## Decision

- **Migration root.** `CodemodBuildRunner` runs the codemods over the nearest folder that holds the entry's folder and
  every project its `.sln`/`.slnx` files list, as long as that folder is inside the work copy. For Chiro, that is
  `Chiro-Gap`. Otherwise it is the entry's folder, as before.
- **The fix loop sees those projects too.** `BuildFixLoop.ProjectsRoot` widens the projects the fixers may change. A
  project above the app folder is keyed `../`-relative to it, and the runner names the build's errors in those projects
  the same way.
- **The build still starts from the entry's solution.** Hidden-error measurement still compiles the entry's folder.
- This changes ADR 0084's "codemods still read and write only the app folder" for solutions that reach outside it.
  Support paths that no solution project lives in (packages, feeds, `lib` folders) are not migrated.

## Consequences

- **Chiro reads "better" against the baseline.** All three `tools/` projects compile. The one error the loop then saw,
  CS1069 for `System.Configuration` in `Chiro.Cdf.Mailer`'s settings, is fixed by the existing forwarded-type fixer.
  - **Failed projects: 9 → 6.** Build errors: 37 → 34.
  - **"Behind failed ones": 21 → 29 projects.** Projects that could not be loaded before are now compiled.
- **What still fails in Chiro is judgment work:**
  - MVC validator adapters (`Chiro.Cdf.Validation`, 26 behind it).
  - WCF service hosting (`UnityWcfExtensions`; out of scope, ADR 0174).
  - A `ChannelFactory` named by configuration (`ServiceHelper`, 18 behind it).
  - An ASMX client proxy.
- **`quelvo migrate` is unchanged.** Pointed at a folder below the solution's projects, it still converts only that
  folder.
