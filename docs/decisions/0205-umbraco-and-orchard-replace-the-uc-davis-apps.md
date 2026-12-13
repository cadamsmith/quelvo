# 0205: Umbraco 8 and Orchard 1.10 replace the UC Davis apps; dependencies get a licence check before import

Date: 2026-12-12

## Context

UC Davis Purchasing (ADR 0153) and CRP (ADR 0154) are MIT. Both build on UcdArch, UC Davis's toolkit on nuget.org,
whose licence reads: "UCDArch is the proprietary property of The Regents … Redistribution and use … are permitted
by nonprofit educational or research institutions for noncommercial use only."

The eval restored and compiled against `UcdArch`, `UcdArch.Mvc` and `UcdArch.NHibernate` on every run, locally and
in CI. ADR 0185's recipe note had already recorded the licence, but only as a limit on porting the toolkit, not on the
eval's own use. Quelvo is a commercial product. The owner decided to take both apps out and find replacements.

Candidates came from `docs/corpus.md` and #3's "Second eval set" item. This time each dependency's licence was checked
too: every package each solution references, on nuget.org, and every binary its repository commits.

- **Umbraco 8** (`release-8.18.15`, MIT): dependencies clean, no committed binaries. Its human port is Umbraco 9, in
  the same repository.
- **Orchard 1.10** (`1.10.x` head, BSD-3): dependencies clean. Its committed binaries are SQL CE and redistributable
  build tools.
- **MVCForum** (MIT): one dependency, Akismet.NET, publishes no licence. It also has no test project.
- **Roadkill v2** (MS-PL): its repository commits Mindscape LightSpeed, a commercial ORM, and Oracle's driver.
  Rejected.

## Decision

- **Decided by the owner:** Umbraco 8 and Orchard 1.10 go into quelvo-corpus (corpus #66, commit `ea39b1a9`) and the
  eval, both as `commonShapes` entries. UCD Purchasing and UCD CRP leave both.
  - **`umbraco-8`:** `Umbraco8/src`, expects `builds` and `testsPass`.
  - **`orchard-1-10`:** `Orchard/src`, with `Orchard/lib` as support; expects `builds` and `testsPass`.
  - Neither expects `replayClean`.
- **The bar stays at 3 or more of six** (owner), counted on the new six: NuGet Gallery, Bonobo, SmartStoreNET,
  Chiro GAP, Umbraco 8 and Orchard 1.10.
- **Import rule:** before an app is imported, every package it restores and every binary it commits gets a licence
  check, not only the app's own licence. A noncommercial or proprietary dependency rules the app out
  (`docs/corpus.md`).
- Umbraco's `NuGet.Config`, which adds a MyGet feed, is not carried as support: every package it needs is on nuget.org.

## Consequences

- **Eval: 0 regressions on the entries both runs share.** `ucd-purchasing` and `ucd-crp` are missing on purpose, and
  `umbraco-8` and `orchard-1-10` are new. The baseline is regenerated. A full run still takes under 3 minutes on the
  author's machine.
- **`umbraco-8`:** 72 build errors, plus 4,291 behind its failed projects (590 in test projects).
- **`orchard-1-10`:** 64 build errors, plus 18,869 behind 80 failed projects (756 in tests). Its 30 .NET Framework-only
  packages include Autofac.Configuration, FluentNHibernate, ImageResizer, IronRuby and Lucene.Net.
- **The bar on the new six: 194 causes, 8,451 errors (1,069 in test projects),** up from 83 and 3,892 with UCD. The two
  CMSs share much more MVC 5 surface with the other apps than UCD did.
  - In all six: `HtmlHelper` (698), `RequestContext`, `HttpContext`, `IController`, `HttpApplication`,
    `HttpRequest.Url`, `RouteTable`, and CS5001 (no `Main`).
- **The "Second eval set" line on #3 is partly met:** Umbraco 8 is in. dasBlog is not.
- **Codemods written from UCD findings stay.** Their comments name UCD as where the pattern was first seen. The
  patterns are general, and the synthetic apps and the other real apps still exercise them.
