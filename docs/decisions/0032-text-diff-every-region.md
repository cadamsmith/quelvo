# 0032: A text body diff reports every differing region, lined up tag by tag for markup and line by line otherwise

Date: 2026-11-26

Amends [0028](0028-diff-engine.md): a text body is no longer one diff around its first difference.

Amended by [0036](0036-markup-tags-compared-as-elements.md): start tags are lined up by a canonical form, so
attribute order, quoting and class order no longer count, and hidden inputs may move within their form.

## Context

The first real replay of the recorded eShop MVC session (#2 status comment of 2026-11-26) showed one diff per page
body, with an excerpt around the **first** difference (ADR 0028). On every page that was the bundle cache-buster in a
`<link>` tag. The cache-buster normalizer (#63) removed it, and the pages still differ, but where, and in how many
places, is unknown from the output and from `result.json` alike, short of diffing the two bodies by hand. Any next
unknown first difference would hide the rest the same way. Issue #60.

## Decision

- **Every region.** After the noise normalizers, the two bodies are cut into tokens and lined up with a shortest edit
  script (Myers). Each changed run is one meaningful diff. A body that only differs in noise is still one harmless
  `body` diff, as before.
- **Tokens.** HTML and XML: each tag, and each text run between tags, with runs of whitespace as one space and
  whitespace-only runs dropped (the same whitespace rule as ADR 0028, applied per token). Pages are compared tag by
  tag, so a page that is all on one line still gets a region per change. Plain text: each line, whitespace kept.
- **Merging.** In markup, two changed runs at most 2 tokens apart are one region (`<td>1</td><td>2</td>` with both
  cells changed is one region, not two split by `</td><td>`). Plain text lines are not merged.
- **Field.** `body line N`, where N is the legacy line the region starts on (for text only the migrated app sends, the
  line of the legacy text that follows it). Several regions on one line get `#2`, `#3`, … (`body line 1 #2`), so fields stay apart.
- **Values.** Each side shows its own line, up to 60 characters before, the region (cut at 240 characters), and up to
  60 after; `<end>` when the region reaches the end of the body. An empty side (added or removed text) shows only the
  context, so the other side shows what is there.
- **Limits.** `MaxDiffsPerItem` (50) caps the regions of one body, with the usual `body (more)` summary. Past 2,000
  inserted plus removed tokens the line-up stops, and everything between the first and the last difference is one
  region, so a body that changed completely costs milliseconds, not seconds.
- **Text output.** `quelvo replay` prints `body: N differing regions` under each request whose text body differs,
  before the regions.
- No `--diff-dir` option (the issue's optional third part): the full bodies are already in `result.json`, and the
  regions now say where to look.

## Consequences

- One page can now give up to 51 meaningful diffs instead of 1, so the meaningful diff count of a run goes up while
  nothing about the apps changed. Compare run counts only across runs of the same quelvo version.
- A field like `body line 42` moves when the legacy page gains or loses lines above it. Anything that matches body
  diffs by field (accepting known differences, #58) should not rely on line numbers.
- Myers finds a shortest edit, not always the one a reader expects: a removed table row can be reported starting at
  the previous row's `</tr>`. The context around each region makes that readable.
- Attribute order and quoting inside one tag still count (ADR 0028): a tag is one token. (Changed by ADR 0036.)
