# 0004: M1 scope limited to MVC 5 / Web API 2 / EF6

Date: 2026-11-24

**Superseded in part by [0011](0011-webforms-in-milestone-1.md):** Web Forms is now in Milestone 1. The rest stands.

## Context

The legacy .NET world is wide: Web Forms, WCF, VB.NET, desktop apps. Web Forms has no ASP.NET Core equivalent
and means a rewrite. The long tail is where Quelvo can eventually differentiate, but M1 has roughly 6–10 weeks
at ~15 hours a week.

## Decision

M1 covers **ASP.NET MVC 5 (+ optional Web API 2, EF6) → ASP.NET Core on .NET 10** only.

- No Web Forms, no WCF, no VB.NET yet. Desktop apps are out of scope for now.
- EF6 stays EF6 (it runs on .NET 10). Moving to EF Core is a separate, later project; never combine the two.

## Consequences

- M1 is achievable and sellable: "we migrate your MVC app and prove it behaves the same."
- Prospects with Web Forms/WCF get an assessment and a quote, or are turned away, until M3.
- The `wcf-to-corewcf` and `webforms-to-blazor` recipes stay placeholders.
- The first eval set and case study start with eShopModernizing (MVC).
- The record/replay engine itself is not MVC-specific: it works at the HTTP level, so it carries over.
