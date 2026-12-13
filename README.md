# ⏩ quelvo

[![CI](https://github.com/cadamsmith/quelvo/actions/workflows/ci.yml/badge.svg)](https://github.com/cadamsmith/quelvo/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/cadamsmith/quelvo/blob/main/LICENSE)

Migrates legacy ASP.NET apps (.NET Framework: MVC 5, Web API 2, Web Forms, EF6) to .NET 10, and **proves the migrated
app behaves the same** as the one it replaces.

> AI tools get it to compile. Compiling isn't working. Quelvo checks that it works.

- **Replay real traffic against both apps.** A recorder in the legacy IIS app captures real requests, scrubbing secrets
  and personal data as it writes them. Quelvo sends them to the legacy and the migrated app on identical database
  snapshots. It compares the responses, what each app wrote to its database and to disk, and the calls it made to
  other services, after filtering out harmless noise (timestamps, GUIDs, tokens).
- **Works on anyone's migration.** Quelvo's own, an AI assistant's, a consultancy's or one done by hand: replay only
  needs two running apps.
- **Deterministic first, AI second.** Mechanical changes are Roslyn and XML codemods: repeatable and tested. They cover
  SDK-style projects, packages, namespaces, `Global.asax` to `Program.cs`, `Web.config` to `appsettings.json`,
  controllers and views. A model is used only for the judgment calls that are left.
- **A report, then a regression suite.** The confidence report lists every difference, open or accepted, and what the
  run doesn't cover. The legacy app's replay can be saved as expected results and turned into an xUnit project. That
  project keeps checking the new app after the old one is gone.

```sh
quelvo scan ./LegacyApp                    # what's in it, and what will block a migration
quelvo migrate ./LegacyApp --build         # codemods, then build and fix what can be fixed mechanically
quelvo replay recording/ --legacy http://legacy --migrated http://migrated --out result.json
quelvo report result.json --app LegacyApp --format html --out report.html
```

> **🚧 Work in progress: being built in the open, not released yet.** Scanning, the codemods, recording, replay and the
> report work today, and CI replays real apps with them. Quelvo isn't on NuGet yet, so run it from source (below).
> The build → fix loop and the AI agent are being built now. Watch the repo to follow along.

## how it works

1. **Record** real HTTP traffic from the legacy app on IIS, with an `IHttpModule`.
2. **Migrate** the code: codemods first, then the build → fix loop, then an agent for what is left, with a person
   reviewing throughout.
3. **Replay** every recorded request against both apps, resetting their databases to the same snapshot first.
4. **Diff** responses and side effects, normalising what is meant to differ.
5. **Report** a verdict per request, and keep the replay as a regression suite.

## try it

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
git clone https://github.com/cadamsmith/quelvo
cd quelvo
dotnet run --project src/Quelvo.Cli -- scan tests/fixtures          # inventory and blocker tables
dotnet run --project src/Quelvo.Cli -- scan tests/fixtures --json   # the same data as JSON
```

| command | what it does |
|---|---|
| `scan <path>` | Finds solutions and projects, measures them, and flags known migration blockers |
| `migrate <path>` | Runs every codemod in place. With `--build`, it then builds, fixes what it can and runs the tests |
| `replay <recording>` | Replays a recording against two apps (or one, against saved expected results) and compares them |
| `replay-suite <folder>` | Writes an xUnit project that replays the migrated app on every deploy |
| `stubs <file>` | Runs stand-in HTTP and SMTP services for the apps to call during replay |
| `report <result.json>` | Turns a replay result into the confidence report, as Markdown or HTML |
| `eval <manifest>` | Runs the corpus through the codemods and the build, and scores it |

Every option is in [docs/commands.md](docs/commands.md). The full walkthrough, from installing the recorder to keeping
a regression suite, is in [docs/run.md](docs/run.md).

## tested on real apps

Quelvo is measured on [**quelvo-corpus**](https://github.com/cadamsmith/quelvo-corpus):
- open-source legacy ASP.NET apps (eShopModernizing, NuGet Gallery, Umbraco 8, Orchard 1.10, SmartStoreNET, YAF.NET
  and more);
- two invented apps, built to have the awkward parts real ones have;
- hand migrations to compare against.

The eval runs every corpus app through Quelvo and compares the result with a stored baseline, so a change that makes
any app worse is caught. On Windows, the corpus's CI builds and runs the legacy apps, then replays them against their
migrations.

## coming soon

- **The build → fix loop** for the common shapes (MVC, Web API, class libraries, EF6), so that more of the corpus
  builds after migration.
- **The agent loop** for what codemods can't do: build, fix, test, replay, and ask a person when it isn't sure.
- **Packaged releases** of the `quelvo` tool and the recorder.

The milestones are in [docs/roadmap.md](docs/roadmap.md), and the work itself is tracked in issues.

## repo map

| path | what it is |
|---|---|
| `src/Quelvo.Core` | Shared domain model: inventory, findings, severities, migration plan, run results |
| `src/Quelvo.Analysis` | Project and package inspection and legacy pattern detection. Powers `scan` |
| `src/Quelvo.Codemods` | Deterministic, idempotent rewrites, run in order by `CodemodPipeline.Default` |
| `src/Quelvo.Recorder.Web` | The `net48` `IHttpModule` that records scrubbed traffic in the legacy IIS app |
| `src/Quelvo.Replay` | Replay, diff, noise normalisers, database reset and side-effect stubs |
| `src/Quelvo.Agent` | Orchestrator, tools, recipe loader and LLM client interfaces (mostly stubs so far) |
| `src/Quelvo.Report` | The migration confidence report, as Markdown or HTML |
| `src/Quelvo.Cli` | The `quelvo` command line |
| `evals/` | Eval manifests (pinned to quelvo-corpus commits), baselines and the eval dashboard |
| `recipes/` | Markdown playbooks the agent loads, one per migration pattern |
| `tests/` | xUnit tests and small invented legacy fixtures |
| `site/` | The site at <https://quelvo.dev> ([site/README.md](site/README.md)) |
| `docs/` | Architecture, migration knowledge, the corpus, the roadmap and every design decision |

## docs

- [Install](docs/install.md) · [Run: record, replay, report, keep checking](docs/run.md) · [Commands](docs/commands.md)
- [Architecture](docs/architecture.md) · [Migration knowledge](docs/migration-knowledge.md) · [Product](docs/product.md)
- [Corpus](docs/corpus.md) · [Roadmap](docs/roadmap.md) · [Site](docs/site.md)
- [Decisions](docs/decisions/): every non-obvious choice is recorded as an ADR; begin with the
  [start here](docs/decisions/README.md) list
- [CLAUDE.md](CLAUDE.md): the rules AI agents follow in this repo

## build

```sh
dotnet build                          # warnings are errors
dotnet test --solution Quelvo.slnx    # xUnit v3 on Microsoft.Testing.Platform
```

## ground rules

- No customer code, recordings or secrets in this repo. Test fixtures are invented.
- API keys come from environment variables or user-secrets only.
- No invented numbers, testimonials or logos anywhere: every number comes from a real run.

## license

[MIT](LICENSE). The site's copy is covered separately ([site/CONTENT-LICENSE.md](site/CONTENT-LICENSE.md)).

Quelvo was built in a private repo from 2026-11-24 and opened here on 2026-12-12 with a fresh history
([ADR 0219](docs/decisions/0219-open-source-fresh-repo.md)). Issue numbers (`#12`) in docs and ADRs written before
then refer to that private archive, not to this repo's issues; [docs/issue-map.md](docs/issue-map.md) maps the ones that
moved here.
