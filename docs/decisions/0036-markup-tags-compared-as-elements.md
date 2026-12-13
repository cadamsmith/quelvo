# 0036: Markup tags are compared as elements: attributes and classes as sets, self-closing void elements alike, hidden inputs anywhere in their form

Date: 2026-11-26

Amends [0032](0032-text-diff-every-region.md).

Amended by [0037](0037-markup-character-references-decoded.md): character references in attribute values and text
are decoded before comparing.

## Context

ADR 0032 lines markup up tag by tag, and a tag is one token, so any difference inside it makes the whole tag differ.
After the origin and date-time normalizers and the accept file, most of the 73 meaningful diffs left on the eShop MVC
replay (cadamsmith/quelvo-corpus#20) were Razor markup style, not behaviour: `rel="stylesheet"/>` against
`rel="stylesheet" />`, class order (`field-validation-valid text-danger`), attribute order (`Title=` first or last),
and the antiforgery hidden input at the start of the form on MVC 5 but at the end on ASP.NET Core. While they remain,
the corpus replay job cannot fail on exit 3, and they hide the few real differences in the output. Issue #68.

## Decision

Markup bodies only (`text/html`, XHTML, XML: the same test as ADR 0028's whitespace rule). Plain text and JSON are
unchanged.

- **Canonical start tags.** Each start tag is parsed into a name and attributes, and tokens are lined up by a canonical
  form: attributes sorted by name and then value, every value written double-quoted, `class` as a sorted set of
  tokens (duplicates dropped). So attribute order, single against double quotes, unquoted values, the spacing before
  `/>`, and class order do not count. Everything else does: a tag name (compared as written), an attribute value, an
  attribute or a bare attribute (`disabled`) added or removed, a class added or removed.
- **Self-closing.** On HTML void elements (`br`, `img`, `input`, `link`, `meta`, …) `<x>`, `<x/>` and `<x />` are the
  same. On any other element the slash still counts: `<div/>` is not `<div>` in XHTML or XML.
- **Hidden inputs within a form.** Before the line-up, every `<input type="hidden">` between a `<form>` and its
  `</form>` is moved to just before the `</form>`, sorted by `name`; inputs that share a name keep their order, since a
  list binds in posted order. Where a hidden input sits inside its form does not change what the form posts. A hidden
  input outside a form, or moved out of its form, stays where it is and still differs; so does one whose value or name
  changed. A `<form>` without a `</form>` is left alone.
- **Tag ends skip quoted values.** The tokenizer ends a start tag at the first `>` outside a quoted attribute value. The
  normalizers write placeholders such as `value="<antiforgery-token>"` into attributes, and pages carry `>` in
  `onclick` scripts; before this, the `>` inside the value cut the tag in two, so the tag could not be parsed. An
  unclosed quote falls back to the first `>`, as before.
- **What a diff shows does not change.** Regions show each tag as the app wrote it, not its canonical form. A body
  whose tokens all match after this is one harmless `body` diff, the same as a body that differs only in noise.
- A tag the parser does not understand (an attribute value glued to the next name, a stray slash) is compared as
  written. End tags, comments, doctypes and text are compared as before.

## Consequences

- On the eShop MVC replay this should remove the markup-style regions; the expected count is a guess until the
  quelvo pin in `quelvo-corpus` is bumped and the job re-run. Run counts are comparable only across runs of the same
  quelvo version (ADR 0032).
- A hidden input reported in a region is shown where the comparer moved it, at the end of its form, with its own
  line number. The context around it can therefore differ from the raw page.
- Attribute names are compared as written, so `Title=` against `title=` still differs; so do `disabled` against
  `disabled="disabled"`. An entity against its character (`&#39;` against `'`) differed too, until ADR 0037. None of these came up on eShop.
- Moving hidden inputs assumes forms do not nest, as HTML requires. A page with nested forms gets its hidden inputs
  moved to the first `</form>`.
- Still not handled, by design: element reordering in general (a moved `<div>` is a real layout change), and a full
  DOM diff with a parser dependency.
