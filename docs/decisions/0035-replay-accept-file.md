# 0035: Known differences are accepted per app in an accept file with a reason each; accepted diffs do not make a result unclean

Date: 2026-11-26

Amends [0028](0028-diff-engine.md) and [0029](0029-replay-command.md).

## Context

`quelvo replay` reports every difference left after the normalizers as meaningful and exits 3 (ADR 0029). Some are
real but expected for any MVC 5 → ASP.NET Core migration, and someone accepts them once: `Cache-Control: private`
against `no-store, no-cache`, `Pragma`, a missing `Vary`, cookie attributes (`samesite`), another minifier's bundles.
Until they can be accepted every real run is not clean, so the corpus job cannot fail on a regression, and a confidence
report cannot say "only accepted differences remain". ADR 0028 left "accepting known ones per run" for later. Issue #58.

Noise that is never behaviour (timestamps, origins) belongs in the normalizers, not here: an accept rule is a
judgment about one app.

## Decision

- **`quelvo replay --accept <file>`,** a JSON file kept next to the app's replay script:

  ```json
  { "accept": [
    { "field": "header Cache-Control", "legacy": "private", "migrated": "*no-cache*",
      "reason": "ASP.NET Core's default for responses with a session; checked with the owner" }
  ] }
  ```

  `field` and `reason` are required; `path`, `legacy` and `migrated` are optional. Every pattern is matched whole,
  `*` matches any run of characters (no other wildcard). `field` and `path` ignore case; values do not. `path` is the
  request path without its query, or with it when the pattern has a `?`. A rule with a `path` never matches a database
  diff (it has no request). A value pattern does not match a side that has no value. Unknown properties are an error,
  so a typo cannot silently widen a rule. Comments and trailing commas are allowed.
- **A third classification, `Accepted`,** with the rule's reason on the diff (`Diff.Reason`). Only meaningful diffs
  are accepted; the first matching rule wins. Harmless diffs stay harmless.
- **Never accepted: `(more)` summaries.** A `body (more)` diff stands for differences that were not listed, so nobody
  can have accepted them. `body*` therefore accepts the listed regions only.
- **Clean** means no meaningful diff (and, as before, at least one request and no request without a response).
  Accepted diffs count as clean.
- **Output.** The counts line becomes `N meaningful, N accepted, N harmless`. An `ACCEPTED` section lists each rule
  with how many diffs it accepted and its reason, and each rule that matched nothing as `unused`, so stale rules show.
  `result.json` has `acceptedDiffs`, and each accepted diff with its classification and reason.
- **Applied after the run,** to the result. The diff engine does not know about it, so the same result can be
  re-classified with another accept file without replaying.
- Body regions are matched by field and value, not by line number (ADR 0032, Consequences): `body*` plus a `path`,
  and value patterns, are the intended way to accept a body region.

## Consequences

- The corpus replay job can fail on exit 3 once its accept file covers the expected differences of the eShop
  migration, making replay a regression check.
- An accept file is a list of judgments about one app: it lives with the app (in `quelvo-corpus`, or in the
  engagement repo), never in `quelvo`.
- A broad rule (`"field": "body*"` without a path) hides real differences. The reason is printed every run, and the
  per-rule count shows how much each rule hides.
- The confidence report (`quelvo report`, #2) can list accepted differences with their reasons, separately from
  meaningful ones.
