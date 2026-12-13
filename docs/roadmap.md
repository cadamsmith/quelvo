# Roadmap

Work state lives in this repo's GitHub issues ([ADR 0009](decisions/0009-state-in-github-issues.md)). Issue numbers in
docs and ADRs written before 2026-12-12 refer to the private planning archive ([ADR 0219](decisions/0219-open-source-fresh-repo.md)); [issue-map.md](issue-map.md)
maps the ones that moved here. Milestone 2 is #9.

## Milestones

| Milestone | State | What it means |
|---|---|---|
| **M1: record, migrate, replay, report** | Done 2026-12-06 | Codemods, a hand migration of eShopModernizing (MVC) and its Web Forms version, record/replay/diff, the confidence report. |
| **M2: assisted tool** | In progress | Common shapes (MVC, Web API, class libraries, EF6) through the build → fix loop, packaged releases, an eval suite with regression detection, Web Forms replay, an agent loop for mechanical changes. |
| **M3: self-serve** | Not started | Windows sandboxing, a self-hosted option, WCF. |

## Open in M2

- Cover the common shapes: MVC, Web API, class libraries, EF6 (current direction: core libraries compile).
- Run repeatably in containers, including Windows containers for the legacy side.
- A second eval set of apps with a human-made modern port as ground truth: dasBlog, SmartStoreNET, Umbraco 8.
- A second deep-tier app run, recorded and replayed end to end: BlogEngine.NET.
- Case study: replay Copilot's upgrade agent output on eShopModernizing, real numbers only, including if it finds nothing.
- Agent loop for mechanical changes: build → fix → test → replay, with tools and human escalation.

## How the issues work

- **One issue per milestone**, with a checklist. A checklist item gets its own issue only when it needs discussion or
  is big enough to track.
- **Progress goes into the issue** as dated comments (`Status, 2026-11-24: ...`); the body holds the checklist
  ([ADR 0016](decisions/0016-status-notes-as-issue-comments.md)).
- **`parked`**: considered and deliberately deferred. **`proposed`**: an idea that needs review before work starts.
- Durable decisions get an ADR in [decisions/](decisions/). Durable knowledge stays in `docs/`. Issues hold state.
