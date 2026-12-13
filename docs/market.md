# Market and competition

First snapshot from planning, **2026-11-24**. Competitor sections re-checked against the vendors' own pages on
**2026-11-30** (issue #6). This market moves fast: re-check before quoting any of it publicly, and link the source.

## Who already does this

### Microsoft: GitHub Copilot upgrade for .NET (the "Upgrade agent")

Formerly Upgrade Assistant; Microsoft's pages also say "GitHub Copilot modernization" and "app modernization".
Sources: [scenarios and skills](https://learn.microsoft.com/en-us/dotnet/core/porting/github-copilot-app-modernization/scenarios-and-skills)
(updated 2026-09-25), [.NET blog](https://devblogs.microsoft.com/dotnet/modernize-dotnet-anywhere-with-ghcp/) (2026-03-12).

- .NET Framework (any version) → .NET 8 or later. C# and VB.
- ASP.NET Framework (MVC and Web API) → ASP.NET Core. **Web Forms → Blazor Server** (the only Web Forms target stated).
- EF6 → EF Core (Code-First, and EDMX → Code-First).
- Runs in Visual Studio, VS Code, Copilot CLI, and as a Copilot cloud agent that opens PRs. Migrating from .NET
  Framework needs Windows.
- Assess → plan → execute, state kept in the repo under `.github/upgrades/`.
- **Validation:** each task must build and pass tests. A "Generating an upgrade test baseline" skill generates
  "behavior-locking tests before an upgrade" for risky projects. No comparison of the running old and new apps is stated.
- Pricing: the cloud agent needs a paid Copilot plan; not stated for the IDE and CLI.
- Azure: "Azure migration" is an opt-in scenario, plus Azure library skills. Not the default path.

### AWS Transform for .NET

Sources: [user guide](https://docs.aws.amazon.com/transform/latest/userguide/dotnet.html),
[pricing](https://aws.amazon.com/transform/pricing/),
[unit tests](https://docs.aws.amazon.com/transform/latest/userguide/dotnet-unit-tests.md) (read 2026-11-30).

- .NET Framework 3.5+ → .NET 8, 10 or 11. C# and VB.NET.
- Project types: ASP.NET (MVC, Web API, Web Forms), WCF, ASMX, WinForms/WPF, Xamarin, class libraries.
  An AWS blog post shows Web Forms → Blazor; the user guide doesn't name the Web Forms target. EF6 isn't named.
- Web console (up to 5,000 repositories in one job), a Visual Studio extension, MCP. No .NET-specific CLI is named
  (the CLI on the pricing page belongs to "AWS Transform custom").
- **Validation:** "local build verification and unit test execution", plus a report. Generated unit tests come
  *after* the port, and AWS says they "do not validate original code functionality in the modernized code."
  Functional checks are left to the developer ("Run your application and confirm its functionality matches the original").
- Pricing: free, within a monthly cap of 50,000 agent minutes.
- AWS steering: ports to Linux and can convert Azure services to AWS equivalents. The Aurora PostgreSQL step from the
  first snapshot wasn't on the pages read: unverified.

### Swimm

Sources: [migration](https://swimm.io/migration), [home](https://swimm.io/),
[service pivot post](https://swimm.io/blog/weve-stopped-asking-customers-to-bet-on-the-right-tool) (2026-05-06).

- A service now, not a SaaS tool: "From Software as a Service to Service as Software." Engineers with agents deliver it.
- Stages: one-week "grounding sample" on your code → a verified map of rules and flows → module-by-module delivery.
- .NET is one line: ".NET Framework and VB6 → Modern .NET", with "tests to show nothing changed that shouldn't".
  The `/solutions/dotnet-migration` URL serves the generic migration page. The "Move .NET forward. With proof."
  tagline from the first snapshot is gone.
- **Parity:** "Parity tests compare the new behaviour with the old for each module we hand over." The method isn't
  described. Their dashboard numbers are labelled "Illustrative example".
- No public prices: the grounding sample ends with "a firm proposal". No public .NET case study.
- SOC 2, ISO 27001, on-prem and air-gapped, customer-managed LLMs. "Work from code and schemas, never production data."
- Funding (~$33M) unchecked.

### Closer on method: other behavioral-verification claims

Not in the first snapshot. Each one makes Quelvo's core claim in some form, so the site never says "only" or "first".

- **Modelcode Morph** ([home](https://modelcode.ai/), [functional verification](https://modelcode.ai/functional-verification),
  [pricing](https://modelcode.ai/pricing)): SaaS with a self-hosted agent. "Run the origin and target applications
  through the same real journeys, then compare observed behavior", recording outputs, state changes and side effects.
  Where the journeys come from isn't stated. Its own pages don't name .NET (a third-party article says C# is supported).
  Self-serve credit pricing ($0 per seat, 40,000 credits a month, $0.01 per extra credit). SOC 2 Type 2, ISO 27001.
  **Closest to replay on method.**
- **Adapt Systems** ([.NET Framework](https://adapt-systems.com/dotnet-framework)): a service ("AI factory") for Web
  Forms, MVC, WCF, EF6 and ASMX. "The AI synthesizes behavioral tests comparing new and legacy system output. Endpoint
  by endpoint, page by page", plus parallel running until cutover. A fixed-price diagnostic, credited toward the
  migration (the same offer shape as Quelvo's assessment), then fixed price per module. No dollar figures.
- **Legacyleap** ([vs AWS Transform](https://www.legacyleap.ai/blog/aws-transform-vs-legacyleap/), 2026-11-27):
  a platform plus services that runs in the customer's environment, sold through Ideas2IT. Web Forms, WCF, VB.NET.
  A QA agent generates "70-80% of the test cases" and checks them against the legacy baseline. $0 assessment up to
  ~50k lines, then a paid pilot.

None of them states that it verifies a migration done by another tool or person, or that its test inputs come from
recorded real traffic.

## How Quelvo compares (2026-11-30)

| | Copilot / AWS Transform | Swimm, Adapt, Legacyleap | Morph | Quelvo |
|---|---|---|---|---|
| Who migrates | You, with a free agent | Their team | You, with their SaaS | You, or anyone |
| Proof the app behaves the same | Builds; tests pass, including generated ones | Generated or undisclosed parity tests | Replayed "journeys", source not stated | Recorded real traffic replayed against both apps, responses and database compared |
| Checks someone else's migration | Not stated | Not stated | Not stated | Yes for MVC and Web API: replay compares HTTP behaviour, not code. Not their Web Forms → Blazor Server output |
| Web Forms target | Blazor Server | Varies | n/a | Razor Pages (unproven, ADR 0012) |
| Public prices | Free / Copilot plan | No | Yes (credits) | Free, open source (MIT) |
| Public .NET case study with real numbers | n/a | None found | None found | eShopModernizing |

Where these leave gaps, and who Quelvo is for: [product.md](product.md). The site's version of this:
[ADR 0055](decisions/0055-site-names-copilot-and-aws-as-complements.md).

## Honest risks

- **Microsoft or AWS could ship built-in behavioral verification for free.** Copilot already generates
  "behavior-locking tests" before an upgrade. Mitigation: stay vendor-neutral (verify anyone's migration), test against
  real traffic rather than generated tests, own the long tail, build public proof.
- **Morph and Adapt already claim side-by-side behavioral checks.** The differences are recorded real traffic as the
  input, working on anyone's migration, published prices, and small customers. Watch them.
- **The market shrinks over time.** Each finished migration is a customer gone. Plan around a 5–10 year window.
- **One maintainer** competing with big vendors.
- **Weak forcing function for 4.8.** .NET Framework 4.8 is still supported as part of Windows, so those buyers
  aren't forced to move. Better urgency: .NET 6/7/8 apps (.NET 8 reached end of support in November 2026) and
  anyone wanting Linux or containers.
