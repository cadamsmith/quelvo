# 0165: Static code reads configuration through a static IConfiguration holder

Date: 2026-12-10

## Context

`System.Web.Configuration` was in the eval's failure groups for 3 entries. Its main use is
`WebConfigurationManager.AppSettings` (19 uses in the files that report it), in static code. `configuration-injection`
(ADR 0042) injects `IConfiguration` into instances and leaves static code, because there's no constructor to take it.
Pointing those reads at `System.Configuration.ConfigurationManager` would compile and return null, since ASP.NET Core
doesn't read web.config. That is the silent failure ADR 0042 exists to prevent.

The owner chose a static accessor in a round of questions, as `httpcontext-current-accessor` does for the request
(ADR 0096, ADR 0113). The same round sent Membership/Roles to a proposed issue (#238), with no code.

## Decision

- **A new project codemod, `configuration-static-accessor`,** runs after `configuration-injection` and before
  `configuration-package`. In static code (a static member, or any member of a static class), reads of
  `ConfigurationManager` or `WebConfigurationManager`, simple or qualified, are rewritten:
  - `AppSettings[key]` and `AppSettings.Get(key)` → `CurrentConfiguration.Value[key]`;
  - `ConnectionStrings[name].ConnectionString` → `CurrentConfiguration.Value.GetConnectionString(name)`.
- **The project gets `CurrentConfiguration.cs`** in its root namespace. `Value` throws until
  `Configure(IConfiguration)` is called, so a missing setup line fails loudly instead of reading nulls. A file outside
  the root namespace gets a using for it. `configuration-package` (ADR 0156) then gives a library the abstractions
  package the holder needs.
- **Setup.** A `Program.cs` that `global-asax-program` wrote gets
  `global::RootNamespace.CurrentConfiguration.Configure(app.Configuration);` right after `builder.Build()`. Other
  projects get a note with that line, for each app that runs the code.
- **Left:** instance code (`configuration-injection`'s, or a person's), other members (`GetSection`,
  `OpenWebConfiguration`, custom configuration sections), and a project that already has a `CurrentConfiguration`.

## Consequences

- **Eval against the ADR 0163 baseline (SDK 10.0.405): 0 regressions, 3 better, 0 new** (this batch: ADRs 0164 and
  0165 together). The baseline is regenerated. `blogengine-net` 307 → 289 distinct errors, `synthetic-webforms`
  146 → 143, `smartstore-net` 170 → 169, none with new errors. `yafnet-v2` doesn't move: its handlers are in a project
  the build doesn't reach yet.
- A static field initialized from configuration reads it when its type is first used. If that happens before
  `Configure`, the read throws (`TypeInitializationException`), which is loud and points at the setup line.
- Each project with static reads gets its own holder. An app that references several such libraries configures each
  one; the notes name them.
