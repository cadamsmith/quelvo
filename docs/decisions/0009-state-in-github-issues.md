# 0009: Work state lives in GitHub issues

Date: 2026-11-24

Superseded in part by [0016](0016-status-notes-as-issue-comments.md): notes are now issue comments.

## Context

The scaffold put the open questions and the Milestone 1 task list in `docs/roadmap.md`. A checklist in a file
needs a commit for every tick, has no place for discussion, and drifts from reality. The owner's
`dataform-cost-check` repo keeps state in issues instead and that worked well.

## Decision

Follow the same pattern:

- One issue per milestone with a checklist; no GitHub milestones or project boards.
- Dated progress and decision notes are appended to the issue body.
- Labels `parked` (deliberately deferred, with "Revisit when") and `proposed` (needs the owner's review first).
- A standing issue for planning assumptions to verify, and one for owner decisions.
- `docs/roadmap.md` shrinks to a pointer and a description of the conventions.
- Agents build only what an open milestone issue asks for.

## Consequences

- State is editable without commits and visible in one place.
- Docs hold durable knowledge; issues hold state. Decisions still get ADRs, linked from the issue.
- Issue numbers are referenced from `docs/roadmap.md`; if the repo moves to a `quelvo` org the links need updating
  (issue transfers keep redirects).
- The repo is private, so strategy can stay in `docs/`. If it ever goes public, review what the issues and docs expose.
