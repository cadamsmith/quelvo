# 0222: The corpus keeps two invented apps, MarloweFleet and PinecrestBookings, at its top level; no synthetic/ folder

Date: 2026-12-13

## Context

`quelvo-corpus/synthetic/` held five invented apps plus a family of four stamped from one starter (ADR 0011,
ADR 0039). With the corpus public (ADR 0221) the owner wanted fewer of them, better names and no `synthetic/` folder.
Only two run through replay end to end: the fat-controller app (`Marlowe.Fleet.Web`, with its `Tidewater.Platform`
package; ADR 0190, 0191) and the static-context app (`Pinecrest.Bookings.Web`; ADR 0127). The Web Forms app was built
and smoke-tested but never replayed (eShop's Web Forms app covers Web Forms replay). The read-only API carried the
recorder probe and safety checks. The four Fenwick apps were compiled only, and were four of the eval's five passes.

## Decision

Decided by the owner.

- **Kept, renamed by folder:** `MarloweFleet/Fleet` (was `synthetic/fat-controller-app`), `MarloweFleet/Platform`
  (was `synthetic/platform-module`, with its feed, `nuget.config` and `pack-platform.ps1` beside it in
  `MarloweFleet/`) and `PinecrestBookings` (was `synthetic/static-context-app`). Code, namespaces and replay scripts
  are unchanged, apart from relative paths.
- **Dropped:** the read-only API, the Web Forms helpdesk and the four Fenwick apps. Their eval entries go.
- **The recorder probe and safety checks move to Fleet** (`record: probe`, checks rewritten to Fleet's JSON actions).
- **Shared scripts** move from `synthetic/` to `tools/`. Each invented folder and `tools/` carries the MIT LICENSE;
  there is no root LICENSE, since the imported apps keep their own.
- **Eval entry names keep the `synthetic-` prefix** (`synthetic-fat-controller`, `synthetic-platform-module`,
  `synthetic-static-context`): the dashboard tells real from invented apps by it.

## Consequences

- 13 eval entries instead of 19; the baseline is regenerated. The 13 remaining entries give the same results as before, except SmartStoreNET's count of errors in projects compiled behind a failed build (ADR 0199), which varies by a few errors from run to run at either corpus commit (12,398 to 12,408 over three runs).
- Codemods lose the template family's spread of package versions and transforms; the public apps (Chiro-Gap,
  BlogEngine.NET, Orchard) still carry EDMX models.
- Older ADRs and corpus notes name the old paths.
