# 0005: Name "Quelvo"

Date: 2026-11-24

## Context

The project needs a name for repos, namespaces and the CLI. Earlier candidates were rejected:

- **Wyvern**: crowded in dev tools and AI, including a CMU programming language.
- **Kestrel**: it is ASP.NET Core's web server.

## Decision

Use **"Quelvo"** as the code name / working brand (`Quelvo.*` namespaces, `quelvo` CLI, `quelvo-*` repos).

Planning left the availability check open: domain, GitHub org, npm and NuGet package names, trademark
databases, and search conflicts ("Quelvo .NET", "Quelvo software").

**Update 2026-11-24:** the owner confirmed the name is fine. Quelvo is the name going forward. Only the outcome
is recorded here, not the individual checks.

## Consequences

- Public artifacts (site, packages, GitHub org) can be created under the name.
- If a conflict turns up later, a rename touches namespaces, project names, the CLI name, repo names and docs;
  supersede this ADR with the new name.
