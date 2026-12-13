# 0016: Status and decision notes are issue comments, not body text

Date: 2026-11-25

## Context

[ADR 0009](0009-state-in-github-issues.md) put work state in GitHub issues and had dated progress and decision notes
appended to the issue body. On the milestone issue (#2) the body grew a long tail of notes below the checklist. The
owner prefers status updates as issue comments.

## Decision

Decided by the owner.

- **Dated notes (`Status, YYYY-MM-DD: ...`, `Decided YYYY-MM-DD: ...`) are posted as issue comments.**
- The issue body holds the checklist and the description. Ticking a checklist item still edits the body.
- This supersedes only the "appended to the issue body" point of ADR 0009; the rest of it stands.

## Consequences

- Each note gets its own timestamp, author and link, and editing the body no longer risks touching earlier notes.
- Notes already in #2's body stay there; they are not moved.
- `CLAUDE.md` and `docs/roadmap.md` describe the new convention.
