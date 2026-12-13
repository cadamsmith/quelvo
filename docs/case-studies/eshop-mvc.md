# Case study: eShopModernizing (MVC) to ASP.NET Core on .NET 10

> **Published** at <https://quelvo.dev/case-studies/eshop-mvc/> on 2026-11-29 (cadamsmith/quelvo-site#8). Change the
> text here first, then copy it to the site's `src/data/case-study.ts` and page. How case studies are written, sourced and published: [ADR 0050](../decisions/0050-case-studies.md).
> Every number below comes from a real run, and each one's source is listed under [Sources](#sources).

## The app

eShopModernizing is Microsoft's public sample of a legacy .NET app (MIT licence, .NET Foundation and Contributors;
upstream commit `63bc9ec`, archived by its owner). Its MVC version is a product catalog: a paged list, item
details, pictures, create, edit and delete through anti-forgery-protected forms, and two Web API 2 endpoints.

| | Before | After |
|---|---|---|
| Framework | ASP.NET MVC 5.2.7 + Web API 2 on .NET Framework 4.7.2 | ASP.NET Core on .NET 10 (`net10.0`) |
| Projects | 2 old-style csproj; the web one restores 48 package references | 2 SDK-style csproj, 8 package references |
| Data access | EF 6.2 on `System.Data.SqlClient` | EF 6.5.2 on `Microsoft.Data.SqlClient` (EF6 kept, not rewritten to EF Core) |
| DI, logging, bundling | Autofac, log4net, System.Web.Optimization | Autofac (registrations unchanged), log4net (same file and format), WebOptimizer (same bundle URLs) |
| Host in CI | IIS Express on LocalDB | Kestrel on LocalDB, same database |
| Build warnings | not measured | 0, with warnings treated as errors |

**Who did the work.** The migration was done file by file by an AI agent (Claude Code), with every problem written
down. Quelvo's codemods didn't exist yet: this was the learning run they were built from. The log's times are the
agent's wall-clock times and say nothing about how long a person would take, so they aren't quoted here.

## Compiling isn't working

The legacy app's smoke suite, 22 checks covering the list, details, pictures, the API and the forms, passed unchanged against the
migrated app on the first CI run against the database. That's where most migrations stop.

The checks compare status codes only. Comparing the actual responses with the legacy app's found five changes that
compiled, passed every check, and were still wrong:

| What changed | How it was found |
|---|---|
| `/api/files` returns a BinaryFormatter payload. .NET 10's `ToList()` sizes a list exactly, where .NET Framework grew it one item at a time, so the list's private fields were serialized differently: 719 bytes against legacy's 721, with the same data. | Byte comparison in CI |
| A 400 or 404 from a controller was a blank page. IIS had filled empty error responses with its own page; Kestrel doesn't. | `quelvo replay` |
| Web API responses lost `Cache-Control: no-cache` and `Pragma: no-cache`, so a proxy or browser could reuse an answer legacy always fetched again. | `quelvo replay` |
| Every form page after the first lost `X-Frame-Options: SAMEORIGIN`, so it could be framed by another site (clickjacking). MVC 5 sent it with every anti-forgery token; ASP.NET Core sends it only with a new anti-forgery cookie. | `quelvo replay` |
| Integer fields (Stock, Restock, Max stock) lost their client-side number check. MVC 5 adds it for every numeric type, ASP.NET Core only for `float`, `double` and `decimal`. | `quelvo replay` |

Two more were caught before they shipped, one by reading the code and one in the rendered HTML:

- A class named `CatalogController2` was never discovered by MVC 5, which needs the "Controller" suffix, so `/api`
  was a 404. ASP.NET Core discovers it: without a fix, `/api` answered 200 with JSON and set a session cookie.
- `Html.ActionLink("[ Cancel ]", "Index", null, new { @class = "..." })` resolves to a different overload in
  ASP.NET Core. The CSS class turned into a query string (`/?class=btn%20esh-button...`) on five links, including
  the home page's "Create New" button.

Each was fixed in the migrated app and checked again.

## The proof

Quelvo's recorder captured the smoke session against the legacy app. Replay then sent the same requests to both
apps, reset each database to the same starting state before its pass, and compared the responses and the final
database state.

| | |
|---|---|
| Requests replayed | 35 (25 distinct) |
| Requests with no open difference | 35 of 35 |
| Open differences | 0 |
| Accepted differences, each with a reason | 88 |
| Harmless differences (known noise: dates, IDs, tokens, server headers) | 202 |

The 88 accepted differences are listed with reasons in the confidence report. They include:

- System.Web marks every response `Cache-Control: private`; ASP.NET Core sends none, or `no-store, no-cache` where
  the session or anti-forgery is involved.
- The bundles come from a different minifier, built from the same files. Legacy's CSS bundle wasn't minified at
  all: its minifier failed on Bootstrap 4 and served the file with an error comment.
- After a successful create, edit or delete, System.Web sent an "Object moved" HTML body with the 302. ASP.NET Core
  sends none. The `Location` is the same.
- ASP.NET Core's anti-forgery cookie is `SameSite=Strict` and its bundles carry `nosniff`. Both are stricter than
  legacy.

Since the report, every new difference fails the CI job. Each one has to be fixed, or accepted with a reason.

## What this doesn't prove

- **Only what was recorded.** 35 scripted requests from the smoke session, not real users' traffic. Pages, inputs
  and roles the session didn't reach weren't compared.
- **Only HTTP and the database.** Email, calls to other services and files on disk weren't compared.
- **Two inputs were missing.** The recorder removes headers it has no rule for. `User-Agent` and an Application
  Insights header went out without their values on all 35 requests.
- **A test setup, not production.** IIS Express and LocalDB, not full IIS and SQL Server. Legacy ran with
  `customErrors` off, so its error pages were the detailed local ones.

## What came out of it

The log has 27 entries: 12 mechanical enough for a codemod, 14 that need judgment and belong in a recipe, and 1
specific to this app. They became 5 new and 11 updated migration recipes, and a ranked list of 10 codemods with 4
scan rules. All of those codemods now exist. `quelvo migrate` runs 12 codemods in all.

On a fresh copy of the legacy app, `quelvo migrate` changes 30 files with 0 failures, and a second run changes
nothing. That output hasn't been built or replayed: the proven app above is still the hand migration.

## Sources

| Claim | Source |
|---|---|
| App, licence, upstream commit | `quelvo-corpus`, `eShopModernizing/UPSTREAM.md` |
| Before/after table, the seven changes, 27 entries and their tags | `quelvo-corpus`, `eShopModernizing/eShopMigratedMVC/MIGRATION-LOG.md` (Result table; entries 13, 14, 22 to 27; Counts) |
| 22 of 22 smoke checks on the first CI run against LocalDB | Same log, timeline and Result; CI run 45608504248 |
| 721 bytes on both sides after the fix | Same log, entry 23; CI run 45612848408 |
| Replay numbers, accepted differences, what isn't covered | [`docs/samples/eshop-mvc-confidence-report.md`](../samples/eshop-mvc-confidence-report.md): CI run 45995703490, corpus `ce8e439`, quelvo `3b105d1` |
| New differences fail CI | `quelvo-corpus`, `eShopModernizing/smoke/mvc/replay.ps1` |
| 5 new and 11 updated recipes; 10 codemods and 4 scan rules | quelvo #25 and #26, as summarized in #2 |
| 12 codemods; 30 files changed, 0 failures, 0 on a second run | quelvo #84 (ADR 0048), status comment on #2, 2026-11-28 |
