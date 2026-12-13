# 0061: Engagements record on the client's staging environment only, and delete everything at the end

Date: 2026-12-01

## Context

Recordings, and the database snapshots that replay resets to, hold whatever data the client's app holds. The recorder
scrubs secrets and personal data at record time ([ADR 0023](0023-recorder-scrubbing-policy.md)), but scrubbing
is pattern-based and can miss things. #7 left where engagements record as an open owner decision, needed before the
first paid engagement records anything. The assessment playbook planned on staging until it was decided.

## Decision

Decided by the owner.

- **Record only on the client's staging environment, with test or masked data.** No production recording in the
  first engagements.
- **Storage:** recordings and snapshots stay in the engagement's private repo or on an encrypted disk. They never
  enter `quelvo` or `quelvo-corpus`.
- **Deletion:** at the end of the engagement, recordings, snapshots and the client's code are deleted, and the client
  gets written confirmation.

## Consequences

- The intake question "Is there a staging environment with test or masked data?" becomes a requirement. A client
  without one needs one set up first, and the assessment says so in its scope and quote.
- Replay proves behaviour on the flows exercised on staging. Real traffic recorded in production would be more
  representative; that is a later decision that needs a data processing agreement and insurance first.
- The statement-of-work template states these rules.
