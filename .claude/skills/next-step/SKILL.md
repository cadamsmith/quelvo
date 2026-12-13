---
name: next-step
description: Look at the GitHub issues and recent history and recommend the next logical thing to work on. Use when the user asks "what's next", "what should I work on", or types /next-step.
---

# Pick the next step

Read-only: recommend, don't start. Work state lives in GitHub issues (ADR 0009), not files.

## Gather

1. Current milestone: "What to work on" in `CLAUDE.md` names it (now #9, Milestone 2). Read its body:
   `gh issue view 3 --json body --jq .body`. Unticked `- [ ]` lines are the candidates; `~~struck~~` lines are moved
   elsewhere and are not candidates.
2. Recent comments on it: `gh issue view 3 --comments` (latest `Status, YYYY-MM-DD:` notes say what just landed and
   what was left half done).
3. History: `git log --oneline -20` and `gh pr list --state open`. Open PRs or a non-clean `git status` mean
   in-flight work: finish that first.
4. Open issues: `gh issue list --state open --json number,title,labels`. Read the bodies of any referenced by a
   candidate (`#14`, `#37`, ...). Issue numbers in older docs are the private archive's: map them with `docs/issue-map.md`.

## Filter (CLAUDE.md "Build only what an open milestone issue asks for")

- Exclude `parked` issues, the "Later" issue (#11), and anything outside the current milestone's checklist.
- `proposed` issues are ideas, not work. Mention one only if a candidate depends on it, and say the owner decides.
- Quelvo is open source and not sold: never suggest outreach, pricing or business setup.
- Milestone 3 (#10) only if there is demand; never suggest it.
- Skip items I can't do alone and say so instead: owner decisions, a Windows environment, legal review,
  anything needing the owner's accounts or permission.

## Rank

Prefer, in order:
1. Finishing in-flight work (open PR, half-done item from the last status comment).
2. Items that unblock others (e.g. an item another checklist line or issue depends on).
3. Items that fit the project's principles: deterministic first (codemod before recipe before prompt), measurable
   (eval/replay coverage), no regressions.
4. Small, shippable pieces over large ones. Split a big item and name the first slice.

## Answer

Give one recommendation, not a survey: the item, its issue/checklist line, why it's next (one or two sentences,
citing what you read), and the first concrete step (files or commands, and which skill helps: `codemod`, `recipe`,
`adr`). Then list up to two runners-up in one line each, and anything blocked on the owner.

If the choice is genuinely the owner's, ask with AskUserQuestion, the recommended option first and labelled
"(Recommended)". Do not start the work until they pick. When it's done, use `close-item`.
