# 0220: ADRs only for decisions someone would re-argue; a short "Start here" list leads the index

Date: 2026-12-12

## Context

The rule was an ADR for every non-obvious decision or assumption. In 18 days that produced 209 ADRs, most of them
recording one codemod's handling of one pattern, a package version or a corpus addition. Now that the repo is public,
a reader can't find the dozen decisions that shape Quelvo among them, and the volume reads as a log, not as design.

## Decision

- An ADR is written only for a decision someone would otherwise re-argue or reverse: scope, architecture, a policy
  later work must follow (privacy, noise, what counts as passing), or a choice between real alternatives.
- What a codemod now handles, package versions, corpus and eval additions and one-off fixes go in the commit message,
  the PR description or the doc they belong to. When unsure, no ADR.
- The index in `docs/decisions/README.md` opens with a "Start here" table of the ADRs that carry the design.
- Existing ADRs stay as they are.

## Consequences

- Fewer, larger ADRs from here on. The `adr` skill and CLAUDE.md say the same thing.
- The "Start here" table is kept by hand: add an ADR to it only when it changes the design at that level.
