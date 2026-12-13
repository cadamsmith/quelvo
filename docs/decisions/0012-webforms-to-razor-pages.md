# 0012: Web Forms pages are rewritten to Razor Pages

Date: 2026-11-24

## Context

[ADR 0011](0011-webforms-in-milestone-1.md) brought Web Forms into Milestone 1 and left the rewrite target open:
Razor Pages, MVC or Blazor. Web Forms has no ASP.NET Core equivalent, so every page is rewritten whichever is chosen.
Quelvo's proof is replay: the same recorded HTTP requests sent to the old and new app, with the responses compared.

## Decision

**Web Forms pages are rewritten to ASP.NET Core Razor Pages.** Decided by the owner.

- One `.aspx` page with its code-behind becomes one `.cshtml` page with its page model.
- Master pages become layouts; user controls become partial views or view components.
- Postback event handlers become page handlers (`OnGet`, `OnPost`, named handlers).

## Consequences

- The migrated app still answers plain HTTP requests with HTML, so replay can compare it with the original.
  Blazor Server would move interaction onto a SignalR connection, which HTTP replay cannot compare.
- This reasoning has not been tested on a real migration. The eShopModernizing Web Forms hand migration is the check.
- A postback does not carry over unchanged: the rewritten page has no ViewState or event-validation fields, and its
  form posts differ in shape. How replay compares the two is still open (issue #2).
- Quelvo's target differs from the Web Forms → Blazor path that `docs/market.md` attributes to Copilot and AWS.
  That is a positioning point only once it is shown to work.
- The recipe is renamed `webforms-to-razor-pages`. It is still a placeholder until the hand migration.
- Customers who want Blazor are out of scope for now.
