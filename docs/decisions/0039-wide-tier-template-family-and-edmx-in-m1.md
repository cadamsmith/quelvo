# 0039: The wide tier grows with a template family and a database-first EDMX app in milestone 1, not with #49's public candidates

Date: 2026-11-27

## Context

[ADR 0025](0025-wide-tier-corpus-check.md) started the wide tier with NuGet Gallery 2020 and left the rest of #49's
candidates unscheduled. Codemod ranks 6 to 10 in #26 are next in milestone 1 (#2), and every codemod so far is tuned
on one real app, eShopModernizing, which is small, tidy and code-first.

The candidates listed in #49 were each chosen to break an assumption, not to match a likely customer. The profiled
legacy apps (#12) describe a more typical line-of-business app: MVC 5 on .NET Framework 4.8, mostly one project,
EF6 database-first with EDMX and stored-procedure imports, config transforms, ELMAH and central sign-on.

Against that, YAF v2 (19-project Web Forms), Bonobo Git Server (Windows auth) and BlogEngine.NET (mixed Web Forms and
Razor, already the M2 deep-tier app) test shapes outside that profile. NuGet Gallery and eShop are both
code-first, so no real EDMX app is in the corpus. Issue #52 (find one) had been moved to M2 on 2026-11-26.

## Decision

The owner decided, on 2026-11-27:

- **Template family in M1.** Build the "template family" synthetic app proposed in #12: one small MVC 5 starter
  (Autofac, one EDMX, about 5 controllers) in several variants that differ in package versions, bundling, Areas and
  config transform sets. Each variant is a `wide-tier.yml` entry in `quelvo-corpus`, checked as in ADR 0025: scan,
  then every codemod alone and chained, with idempotency.
- **EDMX search back in M1.** Search for a public database-first EDMX app (#52) with the criteria written there: MVC 5
  on .NET Framework, at least one `.edmx` with `EntityDeploy`, a licence that allows a private copy, bigger than a
  sample. Stored-procedure imports are preferred, not required. If none is suitable, grow the synthetic EDMX apps
  instead (more entities, stored-procedure imports, several EDMX files).
- **Not now:** YAF v2, Bonobo Git Server and BlogEngine.NET stay out of the wide tier. BlogEngine.NET is still the M2
  deep-tier app (#3).
- **Order in M1:** `quelvo report` with the eShopModernizing (MVC) sample report, then these two wide-tier items, then
  codemod ranks 6 to 10.

## Consequences

- Codemod ranks 6 and 7 (`ConfigurationManager` → `IConfiguration`, EF6 contexts) get EDMX and transform coverage
  before they are written, from apps shaped like the profiled apps.
- The template family is synthetic, so it carries the same caveat as the other synthetic apps: it models what the
  profile found, which is better than general knowledge, but it is still our own design.
- Real Web Forms coverage stays thin: eShop's small Web Forms app and the synthetic one (ADR 0011).
- #3 no longer lists the EDMX item; #2 does.
