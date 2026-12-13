# 0050: Case studies are drafted here and published to quelvo-site only with the owner's yes

Date: 2026-11-29

## Context

Milestone 1 (#2, "Sell") asks for a public case study of the eShopModernizing (MVC) migration. ADR 0049 left case
studies off `quelvo-site` until the write-up exists. Several things make a sales write-up easy to get wrong here:

- `quelvo-site` is public, and its git history keeps whatever is committed, drafts included.
- The evidence (CI runs, the migration log, the migrated tree) is in the private `quelvo` and `quelvo-corpus` repos,
  so links to it don't work for a public reader.
- The eShop migration was done by an AI agent working by hand, before the codemods existed. Its log's times are the
  agent's and mustn't be read as a person's.
- A replay that comes out "clean" can still have accepted differences, and accepted isn't the same as identical.

## Decision

- **Drafts live in `docs/case-studies/<app>.md` in this repo**, marked as drafts. Nothing goes to `quelvo-site`
  until the owner approves the text for publication.
- **Every number has a source** in a Sources table at the end: a file in a repo, a CI run ID, or a commit SHA.
  The public version gives these as plain text rather than links, unless the evidence has been made public on purpose.
- **Say who did the work and with what.** Hand, agent or tool, and which Quelvo tools had a part. Output from a tool
  that wasn't built and replayed is labelled as unverified.
- **Report the replay result in full:** open, accepted and harmless, not only "0 differences". Include the report's
  list of what it doesn't cover.
- **No times from agent sessions** as a measure of effort.
- Client case studies still need the client's agreement (ADR 0018, ADR 0049). This ADR covers the open-source ones.

## Consequences

- The #2 case-study item stays unticked until the write-up is live on the site.
- When the site gets a case-studies section, it copies the approved text from here, with its sources, the way
  `src/data/report.ts` copies the report numbers.
- If the migration log or the migrated eShop tree is opened later, the public version can link to it. That needs its
  own decision.
