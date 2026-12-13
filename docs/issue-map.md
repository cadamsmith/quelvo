# Issue map: private archive → this repo

Quelvo was planned in a private repo until 2026-12-12 ([ADR 0219](decisions/0219-open-source-fresh-repo.md)). On
2026-12-13 its open product issues were re-created here, scrubbed of private and business material, each opening with
the number it had. Numbers couldn't be kept: this repo's #1–#8 were already pull requests, and GitHub numbers issues
and pull requests from one sequence. An issue number written in a doc or ADR before 2026-12-12 is the archive's; look
it up here.

| Archive | Here | Title |
|---|---|---|
| #3 | [#9](https://github.com/cadamsmith/quelvo/issues/9) | Milestone 2: assisted tool |
| #4 | [#10](https://github.com/cadamsmith/quelvo/issues/10) | Milestone 3: self-serve (only if there is demand) |
| #5 | [#11](https://github.com/cadamsmith/quelvo/issues/11) | Later: ideas outside the current milestones |
| #9 | [#12](https://github.com/cadamsmith/quelvo/issues/12) | Parked: EF6 to EF Core migration |
| #10 | [#13](https://github.com/cadamsmith/quelvo/issues/13) | Parked: calibrated decision model (Jev) for high-volume decisions |
| #49 | [#14](https://github.com/cadamsmith/quelvo/issues/14) | Proposed: broaden the corpus with a wide tier of public apps |
| #59 | [#15](https://github.com/cadamsmith/quelvo/issues/15) | Proposed: stop counting User-Agent and telemetry headers as redacted replay input |
| #89 | [#16](https://github.com/cadamsmith/quelvo/issues/16) | Proposed: point each scan finding at its recipe or codemod |
| #97 | [#17](https://github.com/cadamsmith/quelvo/issues/17) | Proposed: sign in through central sign-on when a recording starts already signed in |
| #98 | [#18](https://github.com/cadamsmith/quelvo/issues/18) | Proposed: let a stub route match on the query, so each user gets their own answers in one run |
| #99 | [#19](https://github.com/cadamsmith/quelvo/issues/19) | Proposed: treat percent-encoding case in URLs as noise in replay |
| #103 | [#20](https://github.com/cadamsmith/quelvo/issues/20) | Proposed: publish the package map as an open, community-maintained dataset |
| #112 | [#21](https://github.com/cadamsmith/quelvo/issues/21) | Proposed: read Web Forms ViewState with the new viewstate-reader library |
| #115 | [#22](https://github.com/cadamsmith/quelvo/issues/22) | Proposed: expose replay and the confidence report to other agents and CI (MCP server, CI gate) |
| #116 | [#23](https://github.com/cadamsmith/quelvo/issues/23) | Proposed: expand replay inputs beyond the recording, with the legacy app as oracle |
| #117 | [#24](https://github.com/cadamsmith/quelvo/issues/24) | Proposed: authorization matrix diff (same routes as each role, old vs new) |
| #118 | [#25](https://github.com/cadamsmith/quelvo/issues/25) | Proposed: silent-break library (recipe + scan rule + codemod + replay probe per break) |
| #119 | [#26](https://github.com/cadamsmith/quelvo/issues/26) | Proposed: upgrade-proofing, keep the replay suite for future runtime and dependency upgrades |
| #214 | [#27](https://github.com/cadamsmith/quelvo/issues/27) | Proposed: find out why the recorder adds about 33 ms to a 2 MiB response |
| #224 | [#28](https://github.com/cadamsmith/quelvo/issues/28) | Proposed: handle ASP.NET Web Site projects (no .csproj) |
| #238 | [#29](https://github.com/cadamsmith/quelvo/issues/29) | Decide how ASP.NET Membership and Roles providers migrate |
| #241 | [#30](https://github.com/cadamsmith/quelvo/issues/30) | Decide what LINQ to SQL (System.Data.Linq) becomes |
| #245 | [#31](https://github.com/cadamsmith/quelvo/issues/31) | Proposed: compare the SQL each replayed request sends (statement count and shape) |
| #246 | [#32](https://github.com/cadamsmith/quelvo/issues/32) | Proposed: report migrated code that no replayed request executed (changed-line coverage) |
| #247 | [#33](https://github.com/cadamsmith/quelvo/issues/33) | Proposed: browser-level replay diff (console errors, failed assets, rendered DOM) |
| #249 | [#34](https://github.com/cadamsmith/quelvo/issues/34) | Proposed: an open-source dotnet tool that converts old-style csproj files to SDK-style |
| #250 | [#35](https://github.com/cadamsmith/quelvo/issues/35) | Proposed: an open-source testing harness for codemods (fixtures plus an idempotency check) |
| #257 | [#36](https://github.com/cadamsmith/quelvo/issues/36) | WCF services: host them through CoreWCF, keeping the SOAP contract |
| #298 | [#37](https://github.com/cadamsmith/quelvo/issues/37) | Get the common-shapes apps' core libraries to compile |
| #300 | [#38](https://github.com/cadamsmith/quelvo/issues/38) | Decide how CAS single sign-on migrates |
| #301 | [#39](https://github.com/cadamsmith/quelvo/issues/39) | Decide what SQL CE (System.Data.SqlServerCe) becomes |
| #306 | [#40](https://github.com/cadamsmith/quelvo/issues/40) | Proposed: a scout skill that finds, vets and tries unseen .NET apps from GitHub |
| #308 | [#41](https://github.com/cadamsmith/quelvo/issues/41) | Proposed: follow a retyped member into other files (RequestContext's .RouteData readers) |
| #310 | [#42](https://github.com/cadamsmith/quelvo/issues/42) | Proposed: Razor helpers the helper codemod leaves alone (App_Code helpers, helpers that return) |
| #311 | [#43](https://github.com/cadamsmith/quelvo/issues/43) | Proposed: WMI (System.Management) gets the System.Management package |
| #312 | [#44](https://github.com/cadamsmith/quelvo/issues/44) | Proposed: IHtmlString and IHtmlContent still mixed after the codemods |
| #314 | [#45](https://github.com/cadamsmith/quelvo/issues/45) | Proposed: add sources beyond GitHub to the scout skill (CodePlex archive first) if GitHub runs dry |
| #316 | [#46](https://github.com/cadamsmith/quelvo/issues/46) | Stray Microsoft.Ajax.Utilities using: its ForEach extension is lost after migration |
| #317 | [#47](https://github.com/cadamsmith/quelvo/issues/47) | ConfigurationManager reads in static readonly fields stay unrewritten in an OWIN-startup app |

Not moved, and still private: the archive's closed issues, Milestone 1 (#2, done), business and planning issues (#6, #7,
#114), the selected-app profiling (#12), personal tooling (#8), agent-automation ideas (#194–#197), the recorder
open-sourcing proposal (#248, done by opening the repo) and the CI-minutes issue (#80, moot on a public repo).
