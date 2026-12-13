# 0189: Migrated apps use DragonBundles 0.8.0 with source maps off; replay calls a script that minifies to the same code harmless

Date: 2026-12-11

## Context

The static-context app's replay against its migrated copy (ADR 0127) has had one meaningful difference left: the
`/bundles/app` script. In the last run's result (quelvo-corpus run 48443531224), the migrated body was 6,501
characters and the legacy one 6,453. With its 10 line breaks and its trailing `//# sourceMappingURL=app.map`
comment removed, it is **identical** to what System.Web.Optimization served. NUglify and WebGrease minified every
file the same.

- **The source map.** DragonBundles publishes a map by default, and the map hands browsers the original, unminified
  scripts. System.Web.Optimization served neither. DragonBundles 0.8.0 added `BundlingOptions.EmitSourceMaps`
  (dragon-bundles #140) to turn it off. Quelvo pinned 0.7.1.
- **The line breaks.** DragonBundles minifies each file on its own, so it can build the map, and joins them with `;`
  and a line break. System.Web.Optimization joined first and minified the whole bundle, on one line. dragon-bundles
  #140 declined a join without the line break, reasoning that the bytes would differ anyway because NUglify replaces
  WebGrease. This replay shows they don't, for this app.
- 0.8.0 also sends `charset=utf-8` with bundles, as System.Web.Optimization did (dragon-bundles #141).

## Decision

- The package map pins DragonBundles **0.8.0**.
- `global-asax-program` writes `options.EmitSourceMaps = false` in `AddBundling`, beside `EmitIntegrity` and
  `EmitDataBundle`, which already match the legacy tags. The migrated site then publishes no more of its source than
  the legacy one did. An owner who wants maps in development turns the option on.
- The line breaks stay in DragonBundles, which matches the owner's call on dragon-bundles #140: the library doesn't
  chase System.Web's bytes, and a replay comparison normalizes. The owner confirmed it after this evidence.
- **Replay normalizes scripts.** When both sides are JavaScript and their bodies differ, both are minified with NUglify
  (the minifier DragonBundles uses) with the same settings, comments dropped. Equal output means the difference is only
  layout, and the body diff is harmless. A text rule such as "a line break after `;` doesn't matter" is not used: after
  `// a comment;` the line break ends the comment, and joining the lines hides the next statement. The minifier sees
  that, and the tests pin it. A body that doesn't parse is compared as text, as before.

## Consequences

- **Eval against the ADR 0188 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new**, with no other change. The
  options only change what the app serves. The baseline is unchanged.
- **Checked by running it.** A migrated copy of the static-context app on 0.8.0 serves `/bundles/app` with
  `charset=utf-8`, no `sourceMappingURL` comment, and `/bundles/app.map` returns 404. Without its 9 line breaks the
  body equals the legacy one byte for byte.
- **The replay rule on the real pair:** the recorded legacy and migrated `/bundles/app` bodies, the latter still with
  its map comment, both minify to the same 6,453 characters.
- The quelvo-corpus `replay-migrated` job measures the whole effect when its pin moves past this change.
- NUglify 1.24.1 is a new dependency of `Quelvo.Replay` (BSD-2-Clause, no known vulnerabilities).
