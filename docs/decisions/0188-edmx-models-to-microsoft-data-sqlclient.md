# 0188: EF6 database-first (EDMX) models move to Microsoft.Data.SqlClient, their connection strings to appsettings.json

Date: 2026-12-10

## Context

ADR 0043 moved EF6 code-first contexts off `Web.config` and onto `Microsoft.Data.SqlClient`, and left database-first
(EDMX) contexts with a note. Proposed #77 described the three changes such a model needs together. Running a migrated
Fenwick app (ADR 0186, 0187) showed that every page reading data failed: "No connection string named 'AssetsEntities'
could be found in the application config file". That shape is in 5 synthetic apps. The owner decided #77: a codemod,
on the new driver, with the connection string read from appsettings.json through the `CurrentConfiguration` holder.

EF6 itself stays. EF 6.5 runs on .NET 10, and the model, the context and its queries are unchanged. Moving to EF Core
would be a rewrite, not a translation, and is not part of this.

## Decision

Three project codemods, because the model and the context are often in one project (a library) and the connection
strings and `Program.cs` in another (the app). A project codemod writes only its own project's files, and projects are
visited in path order within a step, so each part runs on the project whose files it changes and reads the others.

- **`ef6-edmx-provider`**, on the project with the `.edmx`, before `configuration-package`:
  - The SSDL's `Provider="System.Data.SqlClient"` becomes `Microsoft.Data.SqlClient`.
  - Each database-first context's `: base("name=X")` becomes
    `: base(global::Root.CurrentConfiguration.Value.GetConnectionString("X"))`. The constructor keeps no parameters,
    so the `new`s of the context and container registrations still compile. That is unlike ADR 0043, which adds an
    `IConfiguration` parameter: the synthetic apps `new` their EDMX contexts in 34 places.
  - The context gets `[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]`, as code-first contexts do.
  - The project's own `CurrentConfiguration` holder is used, or a new one is written (ADR 0165's text).
    `configuration-package` then gives a library the abstractions package.
  - All or nothing per project, with a note instead: a project that configures EF6 itself (one `DbConfiguration` per
    AppDomain), an `.edmx` with no database-first context in its project, and a project with another type named
    `CurrentConfiguration`. A model on another store provider is left with a note.
  - The context file is generated. The note says regenerating it from the model undoes the change, and that the EDMX
    designer needs `System.Data.SqlClient` back to open the model.
- **`ef6-edmx-connection-strings`**, on the app project: in `appsettings*.json`, an EntityClient connection string
  whose `metadata=` names only moved models, in the project or one it references, gets
  `provider=Microsoft.Data.SqlClient`. A model in a subfolder is matched by its file name: the build names its
  resources `Folder.Model.csdl`. A string naming a model left on the old provider is left too: if the SSDL and the
  connection string disagree, EF6 fails at the first query.
  - **`Encrypt=False`** is added to the provider connection string when it doesn't set `Encrypt`.
    `System.Data.SqlClient` did not encrypt by default and `Microsoft.Data.SqlClient` does, which a server without a
    trusted certificate refuses. This keeps the old behaviour and leaves a note. ADR 0043's code-first contexts don't
    get this: their connection strings are not touched by any codemod. That inconsistency is known and left for now.
- **`configuration-holder-setup`**, on the app project: a `Program.cs` written by `global-asax-program` gets
  `Configure(app.Configuration)` for every `CurrentConfiguration` holder in the app or a project it references that
  isn't set up yet. Until now a holder in a library only got a note (ADR 0165), so its `Value` threw at run time.
- `ef6-context-configuration` no longer notes a database-first context that `ef6-edmx-provider` moved.

## Consequences

- **Eval against the ADR 0187 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** No build errors were added
  or removed. The baseline is regenerated.
  - The 7 apps with EDMX models now take the new steps: the 4 Fenwick apps, `synthetic-static-context`,
    `synthetic-read-only-api`, `synthetic-fat-controller` and `chiro-gap`. The synthetic ones still build and pass
    their tests.
  - `ucd-purchasing`, `yafnet-v2` and `smartstore-net` take one more step: `configuration-holder-setup` sets up a
    library's holder. In ucd that is `Purchasing.WS`, whose settings reads (ADR 0176) would have thrown at run time.
- **Run, not just built: partly.** `synthetic-fenwick-assets`, from the eval's migrated folder on macOS:
  - Its home page error moved from "No connection string named 'AssetsEntities' could be found in the application
    config file" to `Microsoft.Data.SqlClient` failing to open LocalDB ("LocalDB is not supported on this platform").
    `System.Data.SqlClient` is not in the stack.
  - That shows the connection string comes from appsettings.json, the model's resources resolve, the provider is
    registered, and the new driver is the one used.
  - There is no SQL Server here, so **a query against a real database is unverified**. So is whether `Encrypt=False`
    is what a given server needs.
- `synthetic-fenwick-permits` has two models in subfolders of one project. The built DLL's resources
  (`Data.PermitsModel.*`, `Data.Reference.ReferenceModel.*`) match the connection strings' `res://` names, and both
  connection strings moved.
- Proposed #77 is done by this.
