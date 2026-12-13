# 0215: Scouting unseen apps, with tuning and holdout apps

## Context

The common-shapes work (ADR 0201, #298) tunes Quelvo against six chosen apps. The bar going down shows Quelvo got
better at those six. It does not show that the fixes generalise, and it finds no failure the six don't have. The owner
asked (2026-12-12) for a steady way to try Quelvo on apps it hasn't seen, find new issues, and consider them for the
corpus (#306).

Three constraints shape it:

- CLAUDE.md allows outside codebases only for aggregate structural analysis, never migration, unless they are imported
  into `quelvo-corpus`.
- ADR 0205 requires a licence check on every package and committed binary before an import.
- `quelvo scan` reads projects and reports packages, blocker rules and an effort band. It does not compile, so it
  cannot count the bar's root causes on an app that hasn't been imported.

## Decision

A `scout` skill (`.claude/skills/scout/`) with the owner's choices of 2026-12-12:

- **Find, vet, scan, then ask.**
  - Candidates come from GitHub search and are vetted by ADR 0205's rule.
  - Vetted apps are scanned. `package_gaps.py` aggregates the scans: the packages no codemod or scan rule names, and
    the rules hit, counted by apps.
  - The scan stage claims nothing about root causes.
- **Clones live in the scratchpad,** never in `quelvo` or `local-analysis/`, and are deleted after the run. Nothing
  is built, restored or run in a candidate before import. Only repo names, licences, package ids, rule ids and counts
  leave it.
- **The owner decides each import.** The skill stops after scanning and asks. Each import gets an `UPSTREAM.md`, a
  corpus README row and an ADR, as before.
- **Imports alternate between tuning and holdout.**
  - The first, third and later odd imports are **tuning apps** (`evals/manifests/scouting.json`). Their new causes
    become `proposed` issues.
  - The second, fourth and later even imports are **holdout apps** (`evals/manifests/holdout.json`). Only their
    totals are reported and tracked; their causes are not read, filed or fixed for.
  - Holdout totals falling as tuning work lands is the evidence that fixes generalise.
- Both manifests use `corpus.json`'s format with `commonShapes: false`, so they don't move the bar.

## Consequences

- **The funnel will be narrow.** Old packages often have only a `licenseUrl`, and committed DLLs are hard to trace,
  so most candidates will stop at vetting.
- **Package gaps are leads.** A package no codemod names may work unchanged on .NET 10.
- **A holdout app stays useful only while nobody looks closely.** If one is ever studied or fixed for, it becomes a
  tuning app, and the next import replaces it as a holdout.
- **Correction to ADR 0214's results:** `KeyValuePair` was not revealed by `RequestContext` code compiling further.
  - It was already a cause in SmartStoreNET and Orchard: `HttpContext.Items` used as a non-generic dictionary
    (`Items.Contains(key)`), where ASP.NET Core's is `IDictionary<object, object?>`.
  - NuGet Gallery made it a third app, with an unrelated error: a `NameValueCollection` passed where ASP.NET Core
    takes query pairs.

## Date

2026-12-12
