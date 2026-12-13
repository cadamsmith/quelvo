# 0201: "Cover the common shapes" closes when every cause shared by 3+ real apps has a codemod; libraries get native types

Date: 2026-12-12

## Context

The owner chose to measure before setting the bar for the #3 line "Cover the common shapes: MVC, Web API, class
libraries, EF6" (2026-12-12). ADR 0199 made the eval compile the projects behind a failed one. In the six real apps in
scope (NuGet Gallery, Bonobo, SmartStoreNET, Chiro GAP, UCD Purchasing, UCD CRP) it found 37,630 errors: 18,777 in app
and library projects and 18,853 in test projects. They trace back to 1,341 root causes, meaning the missing type,
namespace or member each message names. 68 causes appear in 3 or more of the six apps and cover 6,309 errors. Raw counts
are dominated by single causes: 9,700 errors are MSTest v1's `Assert` in one test project.

The decision on class libraries that use `HttpContextBase` and its relatives waited for these numbers. They cause 615
source errors across all six apps, and 287 more CS7069 errors come from precompiled packages that reference
`System.Web`. Microsoft's adapters (2.3.0) ship no `System.Web` assembly, so they don't fix the CS7069 ones. The largest
causes shared next to them, `RouteValueDictionary`, `UrlHelper` and `RouteData`, are MVC types the adapters don't
provide.

## Decision

Decided by the owner.

- **The bar:** every root cause that appears in 3 or more of the six in-scope apps gets a codemod, or a build → fix
  fixer where only the build can reveal it. When none is left, the line is done. Each app's remaining errors belong to
  the "Agent loop for mechanical changes" line.
- **Test projects count.** Their errors are causes like any other. The test frameworks themselves are causes
  (MSTest v1 to MSTest, NUnit 2 to NUnit 3), so the apps' own tests can run after migration, as the eval's `testsPass`
  expectations ask.
- **Libraries get native ASP.NET Core types,** not the System.Web adapters. `HttpContextBase` becomes `HttpContext`,
  `HttpRequestBase` becomes `HttpRequest`, and so on, with member rewrites as in ADRs 0096 and 0097. That gives one
  style in a migration, since the MVC types need native rewrites anyway, and every gap is a compile error. Replay
  checks that the rewritten members behave as System.Web's did.
- **Causes are counted by apps reached, never by occurrences.** "Root cause" means the type, namespace or member a
  compiler message names. Messages that name none count each as its own cause.

## Consequences

- The work is 68 causes as of ADR 0199's run. Fixing one layer can reveal more: a type that resolves exposes its
  members. The count is re-measured after each round, and a newly revealed cause shared by 3+ apps joins the bar.
- The eval doesn't compute root causes yet. The next round adds that to its failure groups, so the bar is measured on
  every run rather than by hand.
- A shared library migrated this way no longer serves .NET Framework apps. A customer migrating several apps over
  months keeps the old version for those, as ported packages already do (ADR 0102).
- The 287 CS7069 errors need replacement packages. They are causes like the rest, and reach the bar if 3+ apps share a
  package.
