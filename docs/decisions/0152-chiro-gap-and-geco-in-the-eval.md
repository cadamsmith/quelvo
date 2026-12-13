# 0152: Chiro GAP and GeCo join the corpus and the eval; the build parser reads MSBuild's error subcategory

Date: 2026-12-09

## Context

ADR 0150 and ADR 0151 added well-known public apps. The owner then asked for apps found by searching GitHub code for
patterns common in real line-of-business apps: CAS sign-on, database-first EDMX, ELMAH, Web API 2, Web Forms with
UpdatePanel and SqlDataSource. About 450 repositories matched. Filtering for a real licence, no fork and a real size
left about a dozen that look like line-of-business apps rather than tutorials. Their file trees were read, and the
owner picked three. One of them, CUAHSI/Azure-Hydroservertools, was dropped after the secret sweep. Live credentials
appear in about ten of its files: Azure SQL admin connection strings, seeded user passwords, a Google OAuth client
secret and an SMTP password. It also bundles the commercial DataTables Editor library.

## Decision

- **Two apps imported into `quelvo-corpus`** (commit `0e078eb`), each with an `UPSTREAM.md`:
  - **Chiro GAP** (Apache-2.0). It is a youth organisation's member administration, last pushed in 2017.
    - 54 projects on .NET Framework 4.5, all old-style.
    - MVC 5 with the Web Forms view engine, WCF services, and EF6 database-first (71 entity types).
    - CAS and Active Directory sign-in, and 12 NUnit/MSTest projects.
    - Its CAS client is a git submodule on a private GitLab, so it is absent from every public clone. That is
      upstream's state.
  - **GeCo** (AGPL-3.0). It is the Lombardy regional council's councillor management, still maintained in 2026.
    - Its two main apps are ASP.NET Web Site projects, with no project file. They are 109+ Web Forms pages on
      ADO.NET and `SqlDataSource`.
    - A third, small Web Application project handles sign-in.
    - Left out for safety:
      - a test config holding a working database password;
      - the FTP publish profiles;
      - photos of people and the council's PDFs;
      - `publiccode.yml`, which names an employee;
      - the `Bin/` binaries, among them proprietary ReportViewer.
- **Both are in the `Wide tier` workflow and in `evals/manifests/corpus.json`.**
  - Gap expects `builds` and `testsPass`. Its entry has `Chiro-Gap/tools` as a support path, for the three tool
    projects its solution references.
  - GeCo expects only `builds`.
- **`BuildOutputParser` reads MSBuild's optional subcategory.** The canonical format is
  `origin : subcategory error CODE : text`. The .NET SDK reports a Web Site project as
  `GC.sln : Solution file error MSB4249: ...`. The parser missed that line, so the eval said "exited 1 with no
  error lines".
- **Build errors carry nothing of the machine, even from outside the app folder.**
  - Gap's missing project sits in a support folder beside the app folder, and the SDK's own `NuGet.targets` reports it.
    The baseline would otherwise have held the eval's temp folder and the SDK's location under the user's home.
  - `BuildOutputParser.Relocate` makes a path under the eval's work folder relative to the app folder
    (`../../Chiro-Gap/tools/...`), in the file, project and message alike.
  - A file outside the work folder keeps only its name.
  - The existing test that no baseline error has a rooted path caught this.

## Consequences

- **17 entries, 8 of them real apps.** Against the ADR 0151 baseline (SDK 10.0.405): 0 regressions, 0 better, 2 new.
  Each new entry stops at a single solution-level error, before anything compiles:

  | Entry | Error | What it means |
  | --- | --- | --- |
  | `chiro-gap` | MSB3202 ×1 | The solution lists a project that is not there (the private CAS submodule). Restore stops for the whole solution. |
  | `geco` | MSB4249 ×1 | The .NET SDK cannot build Web Site projects ("the ASP.NET compiler is only available on the .NET Framework"). |

- **Both errors point at work for Quelvo itself:**
  - **Missing projects (MSB3202).** A solution that lists a project that is not there is common in real repos:
    submodules, deleted projects, private dependencies. A deterministic build → fix loop fixer could take such a
    project out of the solution and report it. The references to it would then fail to compile, visibly. This
    belongs to the agent loop line of #3.
  - **Web Site projects.** `quelvo scan` and the codemods do not see them at all. For GeCo they see only the
    sign-in project (869 lines). Supporting them is a scope question for the owner, filed as a `proposed` issue.
- **Hydroservertools stays out.** Its upstream repository is public with those credentials in it. Telling its owners
  is the owner's call, not something Quelvo does.
