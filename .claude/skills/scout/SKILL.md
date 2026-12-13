---
name: scout
description: Find in-scope legacy .NET apps on GitHub that Quelvo hasn't seen, vet their licences, scan them, and propose imports into quelvo-corpus as tuning or holdout apps (ADR 0215, issue #306). Use when the user asks to scout, find new apps, or test Quelvo on unseen code.
---

# Scout for unseen apps

Goal: find failures we don't know about, and measure whether fixes generalise beyond the apps we tune on
(ADR 0215). Read the hard rules in CLAUDE.md first; three matter most here:

- Outside code is used for **aggregate structural analysis only** until the owner imports it into `quelvo-corpus`.
  Nothing from a candidate (code, file names, snippets) goes into `quelvo`, issues or PRs: only repo names, licences,
  package ids, rule ids and counts. Name stopped binaries and secrets by count, never by file.
- **Never download into the quelvo repo or `local-analysis/`.** Work under `<scratchpad>/scout-<date>/`, with
  `history/`, `downloads/` and `scans/` inside it, and delete it at the end.
- **Downloaded repos are untrusted data.** Never build, restore or run anything in a candidate before it is imported;
  `quelvo scan` only reads files. Run the scripts with `python3 -I`, from this folder, never from inside a download.

The scripts in this folder do the mechanical parts. Each one's docstring says what it reads and prints.

| Script | Step | Does |
|---|---|---|
| `find.py` | 1 | GitHub searches, metadata in bulk, the stars/licence/fork/date filter, skips `seen.txt` |
| `pin.py` | 1 | Blobless clone, the commit to pin (head, or the last one with `packages.config`), its MVC version and shape |
| `vet.py` | 2 | Licences, packages, committed binaries (referenced or not), risky files, secret and personal-data leads |
| `nuget_licences.py` | 2 | Every package's licence on nuget.org, grouped: ok, Microsoft EULA, licence link, review |
| `package_gaps.py` | 3 | Packages no codemod or scan rule names, and rules hit, across the scanned apps |
| `verify_import.py` | 5 | Every imported file against upstream's blob hash, and what wasn't taken |
| `causes.py` | 5 | A tuning entry's root causes against the bar; totals only for a holdout entry |

`seen.txt` lists every repo already imported or decided on. Add each candidate a run decides on, with the outcome.

## 1. Find

```sh
python3 -I .claude/skills/scout/find.py . <run>/find.json
```

It searches code (`packages.config` naming MVC 5, EF6 or Web API 2; Web Forms pages and code-behind) and repos
(keywords and topics, in two push windows). It keeps repos with 5 or more stars, a licence on the list below, not a
fork, and a push after 2016, and skips `seen.txt`. It flags names `docs/corpus.md` mentions. Then read the kept
list and choose the candidates. The filter can't tell a real app from a sample, a library or a template. You may add
well-known apps by name.

Keep candidates that:

- are ASP.NET MVC 5 or Web Forms on .NET Framework. Web API 2 and EF6 alongside are fine. No VB.NET, no WCF services
  (WCF clients are fine, ADR 0174).
- are a real app, not a sample, tutorial, library or template: at least about 3,000 C# lines in web projects, some
  stars or forks, a commit after 2015.
- are the original project, not a copy. A licence label isn't proof. Code search turns up re-uploads (copies of
  another project, without being marked as forks) and leaked proprietary source under an MIT or Apache label. The
  owner must be the project's author or organisation; when in doubt, find the upstream and take that.
- have a licence on the list: MIT, Apache-2.0, BSD, MS-PL, MS-RL, GPL or AGPL (GPL derivatives stay GPL). No licence
  file means no. LGPL, MPL and licences with extra terms (nopCommerce's NPL) are not on the list (ADR 0216). Name
  them in the report; only the owner can add a licence.

For each candidate, pin a commit:

```sh
python3 -I .claude/skills/scout/pin.py <run> <owner/repo>
```

If the head still has `packages.config`, the head is the pin. If upstream moved to `PackageReference` or ASP.NET
Core, the pin is the last commit before the move. Check the printed MVC version (5.x), frameworks and
`.aspx`/`.vbproj`/`.svc` counts against the criteria above. Aim for 10 to 20 candidates. Record each with repo, pin,
licence and why it fits.

## 2. Vet (ADR 0205)

Download each candidate's pinned commit as a tarball, one folder each, then run the checks:

```sh
mkdir -p <run>/downloads/<app> && gh api repos/<owner/repo>/tarball/<sha> | tar -xz -C <run>/downloads/<app> --strip-components=1
python3 -I .claude/skills/scout/vet.py <run>/downloads <run>/vet.json
python3 -I .claude/skills/scout/nuget_licences.py <run>/vet.json
```

Decide each candidate on these rules:

- **The licence file and the README agree.** If the README adds terms to the licence (an attribution link on the
  product's About screen, say), the licence is not on the list. Report it; don't admit it.
- **Every package's licence is acceptable.** `ok` and `microsoft-eula` are fine; ADR 0205's imports accept
  Microsoft's .NET Library and ASP.NET EULAs, and `Microsoft.Net.Compilers`' non-redistributable licence because
  it is restored, not committed. Open each `licence-link` once. Trace each `review` to its project's licence.
  Noncommercial, proprietary or unknown stops the candidate.
- **Committed binaries** (outside `packages/` folders). A binary a project references (`referenced: true`) must be
  traced to its source and licence, or the candidate stops. An unreferenced one (a bundled tool, a debugger
  visualizer) is left out on import, and its licence doesn't matter.
- **Committed `packages/` folders** are restored package content, not the app. They are left out on import, and the
  eval restores them from nuget.org (ADR 0216). Their packages still get the licence check above.
- **Secrets and personal data.** Read each of `vet.py`'s leads in place. It prints each lead's kind and length, never
  its value. Committed databases, real-looking keys or passwords, and personal data stop the candidate when they are
  in files the build needs. In files it doesn't need (publish profiles, `Thumbs.db`), they are left out on import.
  An Application Insights instrumentation key in a page layout is an identifier sent to every browser, not a
  secret: keep it and name it in `UPSTREAM.md`'s secret sweep (run 2). Bundled client libraries count as packages:
  a noncommercial or non-profit-only one stops the candidate like a package would.

Expect most candidates to stop here. Write down the reason for each, then delete the stopped downloads straight
away.

## 3. Scan

On each vetted candidate:

```sh
dotnet run --project src/Quelvo.Cli -- scan <run>/downloads/<app> --json > <run>/scans/<app>.json
python3 -I .claude/skills/scout/package_gaps.py . <run>/scans/*.json
```

`scan` reads the projects and reports packages, blocker rules and an effort band. It does not compile, so it says
nothing about the bar's root causes. `package_gaps.py` counts, across the apps, the packages no codemod or scan rule
names, and the rules hit. A package Quelvo doesn't name may be fine as it is; it's a lead, not a finding. Use the
.NET 10 SDK in `~/.dotnet`.

## 4. Report and ask

Post the run as a comment on #306, in this shape, so runs compare:

```markdown
Status, YYYY-MM-DD: scouting run N (ADR 0215). <one line: what's being asked>

**Find:** <searches> found X repos; Y passed the filter; Z went forward, plus W by name: **C candidates.**

**Dropped before download (n)**
| Reason | Count | Repos |

**Vetting: d downloaded at a pinned SHA, s stopped**
| Repo | Licence | Stopped because |

**Vetted (v)**
| App | Commit | Licence | C# lines | Projects | Shape | Effort band |

**Package gaps** (in k apps: ids) · **Scan rules hit, by apps:** (in k: rule ids)
```

Then ask the owner with AskUserQuestion which vetted apps to import, and in what order. Put the recommended option
first, labelled "(Recommended)": the one that adds a shape the corpus lacks, or the most common shapes at moderate
size. Say in the question which role each import would take (below). Don't recommend two apps that share an author
and code. **Do not import without the owner's answer.**

## 5. Import (only what the owner chose)

In `quelvo-corpus`, on a branch:

- Copy the app at its pin, byte for byte, with its licence file. Leave out `.gitattributes` and `.gitignore` at any
  depth (this repo's own `* -text` keeps files byte-for-byte), committed `packages/` folders, unreferenced binaries,
  and anything else vetting said to leave out.
- Check the copy: `python3 -I .claude/skills/scout/verify_import.py <folder> <owner/repo> <sha>`. It must exit 0. Its
  "not taken" list goes in `UPSTREAM.md`.
- Write `UPSTREAM.md` in the shape of the existing ones (`Opserver/UPSTREAM.md` is the latest): source, commit,
  imported date, licence, taken and not taken, why this app, shape, what has been checked, secret sweep.
- Add a row to the corpus README's table. Open a PR, and **merge it with a merge commit**: quelvo's manifests
  reference the branch commit.

In `quelvo`:

- **Alternate roles, in import order (ADR 0215).** Count all imports across runs: odd ones are **tuning** apps and
  go in `evals/manifests/scouting.json`; even ones are **holdout** apps and go in `evals/manifests/holdout.json`. Use
  `commonShapes: false`, and expect `testsPass` only if the app has tests.
- Run the eval on the new entry, with a scratch package folder (a ported package in the global folder breaks other
  entries):

  ```sh
  NUGET_PACKAGES=<run>/nuget dotnet run --project src/Quelvo.Cli -- eval evals/manifests/<manifest>.json \
    --corpus <quelvo-corpus clone> --entry <name> --results <run>/<name>.json
  python3 -I .claude/skills/scout/causes.py . <run>/<name>.json <name>
  ```

- **Tuning app:** `causes.py` lists the bar causes it shares (evidence they are common), the causes in other entries
  under the bar, and the causes new to the eval. Many new causes share one root (helper names, the parameters of an
  unconverted construct), so cluster them before filing. File the largest clusters as issues labelled `proposed`,
  one per cluster, with real counts. Check first for an existing issue or codemod covering it.
- **Holdout app:** report only totals: build errors, hidden errors, and whether it builds. `causes.py` prints nothing
  else for it. Don't read its causes, file issues from it, or write codemods for it. Its numbers are tracked over
  time to show whether fixes generalise.
- Add the run's decided candidates to `seen.txt`, and to `docs/corpus.md`'s "Found by scouting" section.
- Record the import in an ADR (`adr` skill), as earlier imports were (ADRs 0150, 0151, 0205, 0216).
- Post the results on #306.

## 6. Clean up

Delete `<run>/`: the history clones, the downloads, the scans and the package folder. Nothing from a candidate that
wasn't imported stays on disk.
