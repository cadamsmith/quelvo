# Blocker scan data

Copied from `docs/blocker-scan/` in the quelvo repo at commit `2e6e9eb919090bb01a6fa4c37b01264575e437d7` (quelvo ADR 0056). Do not edit here: change the
rules or cases there, regenerate them, and copy them back.

- `rules.json`: the package rules and the four single-file web.config rules of `quelvo scan`.
- `cases/`: synthetic inputs and the findings quelvo's real analyzers give for them. `npm test` checks that
  `src/lib/blocker-scan.ts` gives the same.

Like the rest of the content here, these files are © Quelvo ([CONTENT-LICENSE.md](../../../CONTENT-LICENSE.md)).
