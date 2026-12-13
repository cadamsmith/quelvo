# 0033: Each target's own origin is noise in its own responses only, and the same URL pointing at different targets differs

Date: 2026-11-26

Amends [0028](0028-diff-engine.md).

## Context

The two targets of a replay run on different hosts or ports. The eShop MVC pages print absolute URLs back to the app
(`<img src="http://localhost:8085/items/1/pic">` on legacy, `:8086` on migrated): 10 of the 12 differing regions on
`/` after ADR 0032 were this (#2 status comment of 2026-11-26, cadamsmith/quelvo-corpus#18). Each app is right to
point at itself, so it is not behaviour. ADR 0028 only reduced an absolute `Location` header to its path. Issue #65.

`INoiseNormalizer.Normalize(string)` does not know which side it is looking at, and the comparers called one
normalize function for both sides.

## Decision

- **Per side.** The comparers (headers, JSON, text) take a pair of normalize functions, one per side
  (`SideNormalizers`). `NormalizingDiffEngine` builds them from two new settings, `LegacyOrigin` and `MigratedOrigin`:
  each side first has **its own** origin replaced with `<target>`, then the shared normalizers run. `quelvo replay` sets
  them from `--legacy` and `--migrated`. The database comparison keeps one shared function: rows are data, not URLs to
  a target.
- **Not in the runner.** The runner keeps each response as it was sent: `result.json` shows the real URLs.
- **What counts as the origin.** The base URL's scheme and authority (`http://localhost:8085`; a default port is left
  out, as `Uri.Authority` does), case-insensitively, as `http://…`, JSON-escaped `http:\/\/…`, and protocol-relative
  `//…`, when not followed by more of a host or port (`http://localhost:80851` is left alone). Percent-encoded origins
  (a `ReturnUrl=http%3A%2F%2F…`) are not covered; they stay meaningful until a run shows one.
- **The same text can still differ.** When both sides send the same URL to the **legacy** origin, the migrated app
  points at the other target (a base URL copied from the legacy configuration). So identical header values, JSON
  strings and bodies are also checked per side, and differ when the two sides' normalized forms differ. This is the
  one way the change can add a meaningful diff where there was none.
- **`Location` keeps its rule** (compared by path and query, ADR 0028). With the origin normalizer it is no longer
  needed between the two targets, but it also treats an absolute and a relative redirect to the same path as the same,
  which browsers do. Dropping it is left for a run that shows a reason.

## Consequences

- Absolute self-links become harmless diffs (`body`, `header Link`, a JSON string) instead of one meaningful region
  each.
- A text region that is reported for another reason shows `<target>` in place of the origin, as it already showed
  other placeholders.
- Every header value, JSON string and body is now normalized even when the two sides are equal, to catch the
  same-text case. Bodies are small next to the time a request takes.
- An app that runs both targets on the same origin (not possible at the same time) gets no help from this, and needs
  none.
