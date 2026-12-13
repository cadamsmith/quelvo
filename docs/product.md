# Product

## What Quelvo is

**One line:** Quelvo migrates legacy .NET Framework applications to modern .NET (currently .NET 10 LTS)
and **proves the migrated app behaves the same** as the original.

**How:**

1. Record real HTTP traffic from the legacy app.
2. Migrate the code: deterministic codemods plus AI agents, with human review.
3. Replay every recorded request against both versions on identical DB snapshots.
4. Diff responses and side effects, filtering harmless noise.
5. Deliver a **migration confidence report** plus the regression test suites to keep it safe.

**Positioning in one sentence:** "AI tools get it to compile. Compiling isn't working. Quelvo proves it works."

**Name:** Quelvo ([ADR 0005](decisions/0005-name-quelvo.md)).

## The wedge: where existing tools leave gaps

Competitors are described in [market.md](market.md). The gaps Quelvo goes after:

1. **Behavioral verification against real traffic.** Copilot and AWS Transform check that the code builds and the
   tests pass, including tests they generate. Swimm, Adapt, Legacyleap and Morph claim parity checks but don't say
   where the inputs come from ([market.md](market.md), 2026-11-30). Quelvo replays traffic recorded on the legacy app
   against both apps and compares responses and database changes. It is vendor-neutral: it can verify a migration
   done by Copilot, AWS, a freelancer, or by hand. No competitor states that it does this.
2. **The long tail:** HttpModules/Handlers, Session/Application state, Membership/Role providers, Crystal Reports,
   Remoting, third-party Web Forms control suites (Telerik/DevExpress/Infragistics). AWS Transform lists WCF and
   VB.NET as supported, so those are no longer a gap by the vendors' own claims. How well their output works on any of
   these is unchecked.
3. **Cloud neutrality / self-hosting:** on-prem, regulated, or air-gapped shops that won't be steered to Azure or AWS.
4. **Incremental cutover:** strangler-fig migration behind a YARP proxy, endpoint by endpoint.

## Who it's for

Teams with a handful of legacy .NET Framework apps that have to move, little or no test coverage, and no wish to
trust a bare AI run on behaviour they can't check.

## What a migration produces

Most legacy apps have little or no testing.

- The **migration confidence report**: the recorded requests replayed against both apps, with every difference
  fixed, accepted with a reason, or counted as harmless noise.
- A **replay regression suite**: the recorded request/response pairs as an xUnit project that runs against the
  migrated app after the migration ([`quelvo replay-suite`](run.md), [ADR 0198](decisions/0198-replay-suite-as-an-xunit-project.md)).

## Related

- How it is built: [architecture.md](architecture.md)
- What breaks in these migrations: [migration-knowledge.md](migration-knowledge.md)
