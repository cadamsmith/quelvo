# 0011: Web Forms joins the Milestone 1 scope

Date: 2026-11-24

The rewrite target left open below was decided in [0012](0012-webforms-to-razor-pages.md): Razor Pages.

## Context

[ADR 0004](0004-mvc5-first-scope.md) limited Milestone 1 to ASP.NET MVC 5 (+ optional Web API 2, EF6) and excluded
Web Forms, because Web Forms has no ASP.NET Core equivalent and means a rewrite. The owner has now decided that
Web Forms is in Milestone 1 as well: in the corpus, in `quelvo scan`, and in migration.

The legacy apps profiled for their shape (issue #12) included no Web Forms app with code-behind, only MVC apps
using `.aspx` files as views. So there is no real shape to model a Web Forms look-alike on.

## Decision

- **Milestone 1 covers ASP.NET Web Forms as well as MVC 5 (+ optional Web API 2, EF6), all → ASP.NET Core on .NET 10.**
  WCF, VB.NET and desktop apps stay out.
- **MVC goes first inside the milestone.** The MVC hand migration is still the first thing done; the Web Forms hand
  migration follows it and reuses what it teaches.
- **Corpus entries for Web Forms:** the eShopModernizing Web Forms solution (imported, MIT), and a fifth synthetic
  app on Web Forms. The synthetic one is designed from general knowledge of Web Forms, not from the profiled apps,
  because none of them is Web Forms.
- The synthetic apps are therefore five: read-only API, platform module package, fat-controller app,
  static-context app, Web Forms app.
- **Not decided here: what Web Forms pages are rewritten to** (Razor Pages, MVC or Blazor). That is an owner
  decision, tracked in issue #7, and no Web Forms migration code is written before it is made.

## Consequences

- ADR 0004's "No Web Forms" line is superseded. Its other points stand: no WCF, no VB.NET, EF6 stays EF6.
- **The 6 to 10 week estimate for Milestone 1 no longer holds.** It was made for MVC only. There is no new figure
  yet: re-estimate after the Web Forms hand migration, from logged hours.
- Web Forms migration is mostly judgment, not mechanics, so it leans on the LLM more than MVC does. "Deterministic
  first" still applies to the parts that are mechanical (project file, config, packages, data access).
- Replay has new work: ViewState and event-validation fields change on every response, and postbacks carry them back.
  They need normalizers, and a rewritten page will not produce them at all.
- The Web Forms synthetic app is less grounded than the other four. Say so wherever it is used as evidence.
- The `webforms-to-blazor` recipe is no longer a deliberate placeholder. Its name presumes a target; rename it if
  the owner picks a different one.
