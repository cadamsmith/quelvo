---
name: adr
description: Record a decision or assumption as an ADR in docs/decisions/. Use when a non-obvious decision is made, or the user says "write an ADR".
---

# Write an ADR

CLAUDE.md: an ADR is only for a decision someone would otherwise re-argue or reverse (scope, architecture, a policy
later work must follow, a choice between real alternatives; ADR 0220). Codemod details, package versions, corpus
additions and one-off fixes go in the commit message, the PR description or the relevant doc instead. When unsure,
don't write one.

1. **Number.** Read "Next free number" in `CLAUDE.md`, and check it against `ls docs/decisions | tail -3`. If they
   disagree, trust the directory and fix CLAUDE.md.
2. **File.** `docs/decisions/NNNN-short-title.md` (kebab-case, short). Use the format of the latest ADR:

   ```markdown
   # NNNN: <the decision as a sentence>

   Date: YYYY-MM-DD

   ## Context
   ## Decision
   ## Consequences
   ```

   Use today's date. Say "Decided by the owner." when it was the owner's call. Numbers in an ADR must come from a
   real run or source (no fabricated stats).
3. **Index.** Append a row to the table in `docs/decisions/README.md`: `| [NNNN](file.md) | one-line decision |`.
4. **Counter.** Bump "Next free number" in `CLAUDE.md`.
5. **Superseding.** Never rewrite an old ADR. Add a new one and mark the old row/file "Superseded by NNNN"
   (or "superseded in part by NNNN" as the README already does).
6. Mention the ADR in the PR description and, if it belongs to an issue, in that issue's status comment
   (see the `close-item` skill).
