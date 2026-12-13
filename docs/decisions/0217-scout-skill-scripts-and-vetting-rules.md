# 0217: The scout skill gets scripts for its mechanical steps, and clearer vetting rules

## Context

Scouting run 1 (ADR 0216) did its mechanical steps with one-off scripts, and some of them were wrong the first time:

- The secret scan read only config files.
- The nuget.org lookup reported `Owin 1.0` and similar as not found, because it didn't normalise versions.
- The commit search walked GitHub's commit list, which isn't first-parent history. It found no `.NET Framework`
  commit for MrCMS, RaccoonBlog and GitCandy. A git history search now finds one for MrCMS (MVC 5.2.6, 2022-02-01),
  so at least that drop was a false negative.
- The cause comparison was a one-off copy of `RootCauses.Of`.

The skill's rules also contradicted each other on binaries ("an untraceable binary stops the candidate" against
"leave out binaries that failed vetting"), and said nothing about committed `packages/` folders, nested
`.gitattributes`, or a README that adds terms to the licence.

The owner chose (2026-12-12) to fix the scripts, the pinning, the rules, the search and the report before run 2. An
eval option that prints causes against the bar (in place of the Python copy) was offered and not chosen. LGPL and
MPL stay off the licence list.

## Decision

- **Scripts in `.claude/skills/scout/`:** `find.py`, `pin.py`, `vet.py`, `nuget_licences.py`, `verify_import.py` and
  `causes.py`, beside `package_gaps.py`. All are stdlib Python, run with `-I`. They read candidate files and never
  run them, and they print counts, kinds and lengths, never secret values.
- **`seen.txt`** lists every repo imported or decided on, with the outcome. `find.py` skips them. MrCMS, RaccoonBlog
  and GitCandy are left out of it, so run 2 looks at them again.
- **Pinning** uses a blobless, no-checkout clone and first-parent history. The pin is the head if it still has
  `packages.config`, otherwise the last commit that does. The script checks that the next commit has none.
- **Downloads** are tarballs at the pinned SHA, not shallow clones: no `.git`, no LFS, no submodules.
- **Binaries:** a referenced binary (a project's `HintPath`) must be traced or the candidate stops. An unreferenced
  one is left out on import.
- **Committed `packages/` folders** and `.gitattributes`/`.gitignore` files at any depth are left out on import, as
  ADR 0216 did.
- **A README that adds terms** to the licence file puts the licence off the list, the same as nopCommerce's NPL.
- **Search** adds Web Forms code queries, topic searches and two push windows. On its test run, `find.py` kept 216
  of 1,648 repos, against run 1's 57 of 629. So it lists code-search hits first, and flags descriptions that mention
  .NET Core.
- **A candidate must be the original project.** The test run turned up re-uploads not marked as forks (a copy of
  SmartStoreNET) and leaked proprietary source under an MIT label. A licence label isn't proof of a licence.
- **The #306 report** follows a template in the skill, so runs compare.
- **`causes.py`** copies `RootCauses.Of` (ADR 0201) and must change with it. For an entry in `holdout.json`, it
  prints totals only.

## Consequences

- Checked on run 1's tuning app: `pin.py` gives Opserver's pin `9fa9c21d`; `verify_import.py` passes the imported
  folder (154 `packages/` files and 2 git files not taken); `causes.py` gives 153 causes, 501 errors, and 47 shared
  bar causes with 116 errors, matching ADR 0216.
- `causes.py` drifts if `RootCauses.cs` changes and it doesn't. If that bites, the eval option the owner passed over
  is the fix.
- Applied to run 1, the new rules change no outcome. DFID AMP's untraced binary is referenced, so it still stops.
  Sheng.WeixinConstruction now stops twice over: for secrets in files the build needs, and for its README's added
  terms.

## Date

2026-12-12
