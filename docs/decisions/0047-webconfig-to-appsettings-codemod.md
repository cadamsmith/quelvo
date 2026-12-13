# 0047: `Web.config` settings move to `appsettings.json` as strings; `SetAttributes` transforms become environment files

Date: 2026-11-28

## Context

Milestone 1 (#2) lists `web.config` → `appsettings.json` as one of the four mechanical codemods. The eShop MVC hand
migration moved `appSettings` and `connectionStrings` into `appsettings.json` (log entries 16 and 17). The
`configuration-injection` (ADR 0042) and `ef6-context-configuration` (ADR 0043) codemods already read these values
from `IConfiguration`. Until the values move, the rewritten code builds and then gets null at run time.

What the corpus has, in the 11 root `Web.config` files next to a project file (11 of the 12 wide-tier apps; the platform module has none):

- Settings are flat `<add>` entries. Many keys contain `:` (for example `Fleet:Environment`). No duplicate keys. No
  `configSource` or `file` attributes, and no settings under a `<location>`.
- Connection strings use `System.Data.SqlClient` or `System.Data.EntityClient` (EDMX).
- The transforms (`Web.Debug.config`, `Web.Release.config`, and `Dev`, `Test`, `Staging`, `UAT`, `Production`) change
  these sections in one way only: `<add xdt:Transform="SetAttributes" xdt:Locator="Match(key|name)">`. There are 57
  for `appSettings` and 24 for `connectionStrings`. `Dev`, `Staging` and the others are build configurations, each
  applied to the base file on publish. Legacy F5 runs the base file with no transform.

Three facts that shape the rewrite:

- On a scratch .NET 10 app, `IConfiguration` reads a JSON `false` back as `"False"` and a JSON `1.50` as `"1.50"`.
  The hand fix wrote `"UseMockData": false`. `bool.Parse` accepts either form, but a string comparison with
  `"false"` would silently stop matching.
- ASP.NET Core picks `appsettings.{Environment}.json` by `ASPNETCORE_ENVIRONMENT`. When none is set, it runs as
  `Production`.
- The root `Web.config` also holds `system.web`, `system.webServer`, `entityFramework`, `runtime` and `system.net`.
  The recipe's later steps need all of that.

## Decision

`webconfig-to-appsettings` is a project codemod (`IProjectCodemod`, ADR 0017). It runs before `configuration-injection`.

- **Scope:** only the `Web.config` (any case) next to the project file, and only its top-level `appSettings` and
  `connectionStrings`. If the project already has an `appsettings.json`, nothing changes and a note says to merge by
  hand. A section with `configSource` or `file` is left in place with a note. So are settings under a `<location>`.
- **appsettings.json:** connection strings go under `ConnectionStrings`, then every app setting as a top-level key,
  in file order.
  - `<clear/>` and `<remove>` are applied. A later `<add>` of the same key, in any case, wins, as in
    `ConfigurationManager`. The JSON provider would otherwise fail on keys that differ only in case.
  - Keys stay flat and spelled as they were: `"Fleet:Environment"` reads the same as a nested object, and flat keys
    cannot clash when both `X` and `X:Y` exist.
  - Every value is written as a JSON string. The writer uses the relaxed encoder, the source's newline and two-space
    indentation.
- **Dropped:** `webpages:*`, and `ClientValidationEnabled` / `UnobtrusiveJavaScriptEnabled` when `true`. When
  `false`, they are dropped with a note: ASP.NET Core turns client validation on by default. An app setting named
  `ConnectionStrings` or `ConnectionStrings:*` is not moved, and a note says why.
- **Transforms:** each root `Web.X.config` whose entries in these sections are all `SetAttributes` with `Match(key)`
  (or `Match(name)` for connection strings) becomes `appsettings.{Env}.json`.
  - The file holds only the values that differ from the base, under the base file's spelling of the key.
  - A key the base file does not have is skipped with a note: XDT never changes a missing key.
  - Any other verb or locator leaves that transform untouched, with a note. A partial environment file would give
    wrong values without any error.
  - `Release` maps to `Production` unless a `Web.Production.config` exists. Every other name, `Debug` included,
    stays as it is.
  - One note per project lists which environment loads each file.
- **Cut, not rewritten:** the moved sections are removed from `Web.config` and from each converted transform as text
  spans, found with `XmlReader` line info. Their lines go too when the section stands alone on them. Everything
  else, including the BOM, comments and entities, stays byte for byte. With no movable section left, a second run
  does nothing.
- **Notes never carry values:**
  - EntityClient connection strings, which still name `System.Data.SqlClient` (#77).
  - Connection strings with `Password`/`Pwd`/`AccountKey`/`SharedAccessKey`, and non-empty keys ending in
    `Password`, `Secret`, `ApiKey`, `AccessKey`, `AccountKey` or `Token`. These belong in user-secrets or environment
    variables (recipe step 6).

## Consequences

- On the corpus, run directly on each web project:
  - It writes `appsettings.json` in all 11 web projects.
  - It writes 23 environment files across 7 of them. The other 4 have no transforms that touch settings: theirs only
    hold commented samples.
  - EntityClient notes: 7 projects.
  - Client-validation-off note: 1 project (the static-context app).
  - Secret notes: none. NuGet Gallery's `ClientSecret` keys are empty.
- **eShop MVC** matches the hand fix's `appsettings.json` with two differences: string values instead of bools, and
  no `Logging`/`AllowedHosts` from the ASP.NET Core template. Neither was in `Web.config`.
- **Wide tier:** 12 of 12 apps, alone and chained, with no failures (local run).
- **Not like the hand fix: `Web.config` stays.** The hand fix deleted it. Here it keeps everything but the two
  sections, as the record for recipe step 5 (`system.webServer` rewrite rules, request limits, auth). Deleting it is
  a later step, once those have moved to `Program.cs`.
- **Comments inside the moved sections are dropped.** NuGet Gallery's `<appSettings>` carries deployment guidance in
  comments. JSON has no place for them; the legacy `Web.config` in git still has them.
- **Environment names are a deploy fact the codemod cannot see:**
  - A server that set no environment now gets `appsettings.Production.json`, which is the old Release publish.
  - A team that published with a `Staging` build must now set `ASPNETCORE_ENVIRONMENT=Staging`.
  - When both `Web.Release.config` and `Web.Production.config` exist, `appsettings.Release.json` is loaded only by
    an environment named `Release`.
  - The note on each project says all this.
- **Not covered:**
  - Merging into an existing `appsettings.json`.
  - Custom config sections, which become options classes by hand (recipe step 4).
  - `App.config` in class libraries, which the host never read.
  - Transforms of anything but these two sections.
  - Secrets: they move as they are and are only flagged.
