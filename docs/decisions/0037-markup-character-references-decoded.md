# 0037: Markup is compared with character references decoded: `&#x2B;` is `+`, `&#39;` is `&#x27;`

Date: 2026-11-26

Amends [0036](0036-markup-tags-compared-as-elements.md).

## Context

With markup compared element by element (ADR 0036) and the migrated eShop MVC app fixed for `X-Frame-Options` and
`data-val-number` (cadamsmith/quelvo-corpus MIGRATION-LOG entries 26 and 27), the Price input on Create and Edit was
still a meaningful region on four requests. A diagnostic run printed the whole tag: the only difference was
`data-val-regex-pattern="^\d+(\.\d{0,2})*$"` on legacy against `^\d&#x2B;(\.\d{0,2})*$` on migrated. The same run
showed validation messages encoded as `&#39;abc&#39;` against `&#x27;abc&#x27;`. MVC 5 and ASP.NET Core encode HTML
with different encoders, and a browser decodes both to the same value. That is noise, so it belongs in the comparer,
not in an accept file (ADR 0035, Context).

## Decision

For markup bodies only:

- **Attribute values** of the start tags ADR 0036 parses are decoded with `WebUtility.HtmlDecode` before the canonical
  form is built (and before `class` is split into tokens).
- **Text runs** are decoded the same way. Their key is marked as text, so decoded text (`&lt;b&gt;` becomes `<b>`) never
  equals a tag.
- Decoding happens once: `&amp;amp;` is `&amp;`, not `&`. A non-breaking space (`&nbsp;`, U+00A0) is not a space.
- What a diff shows does not change: regions show the text as the app sent it.

## Consequences

- An app that changes from one encoder to another (MVC 5's `HttpUtility` to ASP.NET Core's `HtmlEncoder`, which
  escapes more characters) no longer shows a region per encoded character.
- Escaped markup against real markup, a different character, and double encoding still differ.
- End tags, comments and doctypes are compared as before. Plain text and JSON are unchanged.
