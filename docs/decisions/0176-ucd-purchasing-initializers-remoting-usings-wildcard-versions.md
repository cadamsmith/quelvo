# 0176: Configuration reads in field initializers, unused remoting-channel usings, and wildcard assembly versions

Date: 2026-12-10

## Context

After ADR 0174, `ucd-purchasing` stopped at 5 distinct errors:

- 4 × CS0103 `ConfigurationManager` in `Purchasing.WS`: instance field initializers such as
  `private readonly string _url = ConfigurationManager.AppSettings["AfsUrl"];`.
  - `configuration-injection` (ADR 0042) leaves them: an initializer runs before the constructor and can't use an
    injected field.
  - `configuration-static-accessor` (ADR 0165) only handled static code.
- 1 × CS0234 in `Purchasing.Jobs.Common`: `using System.Runtime.Remoting.Channels;`, with nothing in the file using it.

Fixing those let the build reach the projects behind them. A single-entry run showed what's next:

- 2 × CS8357 in two job projects. Their `AssemblyInfo.cs` gives `[assembly: AssemblyVersion("1.0.*")]`. Old-style
  projects built non-deterministically. SDK-style projects default to `Deterministic=true`, which refuses wildcards.
- 101 errors in `Purchasing.Mvc`, now compiled for the first time:
  - 43 × CS0616 for custom authorize attributes, the same shape as Bonobo's (ADR 0125), which waits on the owner;
  - `SessionStateAttribute`, `OutputCache`, `ChildActionOnly`, `HandleErrorAttribute`;
  - `System.DirectoryServices.Protocols`;
  - one RZ1031.

## Decision

- **`configuration-static-accessor` also rewrites reads in an instance field's or auto-property's initializer.**
  These are the same reads it rewrites in static code, through the `CurrentConfiguration` holder. An initializer can't
  use instance members, so the holder is the only exact way in. Other instance code stays `configuration-injection`'s.
  `InStaticCode` is shared with `hosting-environment-static-accessor` and is not changed.
- **`gone-namespace-usings` lists `System.Runtime.Remoting.Channels`,** with its public types. .NET 10 has no remoting
  channels. A file that names one of those types keeps the `using`, so the error points at the use.
- **`sdk-style-conversion` writes `<Deterministic>false</Deterministic>`** when the project compiles an
  `AssemblyInfo.cs` whose `AssemblyVersion` or `AssemblyFileVersion` has a `*` (outside a line comment). If the old
  project sets `Deterministic` itself, nothing is added. Versions keep being stamped as the old build stamped them,
  instead of the wildcard being dropped and the version changing.
- **Left for later:** `Purchasing.Mvc`'s errors. The authorize attributes wait on the owner's decision, as Bonobo's do.

## Consequences

- **Eval against the ADR 0174 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 5 to 101 distinct errors, and all 101 are in `Purchasing.Mvc`. 10 of its 12 projects
    now compile: the libraries, the WCF client project and the job projects. `Purchasing.Tests` references the web
    project, so it isn't compiled until that builds.
  - The web project compiling for the first time is what shows the 101. It is the same stage with errors added, so the
    comparator says "same" (ADR 0082).
  - No other entry changed.
- A library whose initializers now read `CurrentConfiguration` needs `Configure(...)` called by each app that runs it,
  as for static code. `Purchasing.WS` gets the holder and the note.
