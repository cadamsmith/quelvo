# 0015: A Web Forms rewrite keeps behaviour, not Web Forms mechanics, and does not keep security holes

Date: 2026-11-25

## Context

[ADR 0012](0012-webforms-to-razor-pages.md) rewrites Web Forms pages to Razor Pages and leaves open how a postback
compares with a rewritten page. The eShop Web Forms hand migration (`quelvo-corpus`,
`eShopModernizing/eShopMigratedWebForms/`, issue #2) had to answer that for its smoke test. Of the legacy app's 26
checks, 22 test behaviour (URLs, status codes, data, quirks such as validators that run only in the browser and
500s for unknown ids). 4 test Web Forms mechanics a rewrite cannot have:

- the form carries `__VIEWSTATE` and `__EVENTVALIDATION`;
- fields post under control-tree names (`ctl00$MainContent$Name`);
- a drop-down value the page never rendered fails event validation with a 500;
- a corrupted ViewState is refused with a 500.

Legacy had no anti-forgery token: ViewState's MAC and event validation were what refused tampered posts. Razor Pages
validates an anti-forgery token on every POST and answers 400.

Separately, the legacy Details and Delete pages print product fields through `asp:Label`, which does not HTML-encode,
and Create and Edit set `ValidateRequest="false"`: a stored cross-site scripting hole. Razor encodes by default.

## Decision

The first and last points were set by the owner's brief for the migration; the second and third are the owner's
answers to two questions asked before the smoke test was changed:

- **Behaviour is kept, quirks included**: URLs (including the physical `.aspx` paths), status codes, error pages,
  client-only validation, the same parsing failures.
- **Web Forms mechanics are replaced by their Razor Pages counterpart, failing the same way.** The forms carry an
  anti-forgery token instead of ViewState and event validation, and a bad token is a 500 (as a tampered postback
  was), not Razor Pages' 400 ([antiforgery-failure-status](../../recipes/antiforgery-failure-status.md)). A value the
  page never rendered is refused by whatever refuses it now (in eShop, the database's foreign key), with the status
  that gives.
- **Form fields post under the legacy control ids** (`Name`, `BrandDropDownList`), not under control-tree names.
  Recorded legacy postbacks therefore cannot be replayed unchanged; that stays the open "Web Forms replay" item on
  issue #2.
- **A smoke or replay check that tested a mechanic is replaced by one that tests its counterpart**, with a comment in
  the check and an entry in the migration log. Checks of behaviour keep their meaning; where only the error text moved
  between .NET Framework and .NET 10, the check matches both texts.

Decided here, as the simplest reading of "behaves the same" for a product that will be shown to clients:

- **A security hole is not reproduced.** Unencoded output stays encoded in the rewrite, and the difference is listed
  in the migration log and must be listed in the client's report. Responses differ only for data containing HTML
  characters.

## Consequences

- The migrated app gains a protection legacy lacked: a POST without a valid token is a 500 where legacy, without
  `__VIEWSTATE`, rendered the page (inferred). Replay must harvest a token per form, as the MVC app already needs.
- Replay compares a postback with its rewritten request by field id, not by name; the normalizer for that is still to
  be built (issue #2).
- "Do not reproduce security holes" will need a list of what counts as one and a line in the confidence report. Only
  unencoded output has been met so far.
- The `webforms-to-razor-pages` recipe, still a placeholder, gets this decision as its first gotchas when it is
  written from the migration log.
