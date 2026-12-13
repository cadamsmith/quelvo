# 0184: [OutputCache] becomes [ResponseCache], with the browser-caching headers MVC 5 sent

Date: 2026-12-10

## Context

`[OutputCache]` appears five times in the corpus: `ucd-purchasing`, Bonobo Git Server, and NuGet Gallery (three). MVC 5's
attribute did two things:

- it kept a copy of the response on the server;
- it sent caching headers: `public, max-age=N` for the default `Location = Any`, `private` for `Client`, `no-cache` for
  `Server` and `None`, and `no-store` with `NoStore`.

ASP.NET Core splits these. `[ResponseCache]` sends the headers. `[OutputCache]` plus `AddOutputCache`/`UseOutputCache`
keeps a server copy under different rules: by default it skips signed-in requests and responses that set cookies.

`ucd-purchasing`'s own team, in their .NET 6 port (`0d73b61b`), turned `[OutputCache(Duration = 14400)]` into
`[ResponseCache(Duration = 14400)]`.

Checked on .NET 10.0.16 in a scratch web app, `[ResponseCache]` sends:

| Attribute | Headers |
| --- | --- |
| `Duration = 14400` | `public, max-age=14400` |
| `Duration = 60, Location = Client` | `max-age=60, private` |
| `Location = None` | `no-cache`, `Pragma: no-cache` |
| `Location = None, NoStore = true` | `no-store, no-cache`, `Pragma: no-cache` |
| `VaryByHeader = "Accept-Language"` | `Vary: Accept-Language` |

## Decision

Decided by the owner: keep the browser half. A new codemod, `output-cache-response-cache`, runs after `mvc-api-moves`:

- **By `Location`:**
  - `Any` (the default) or `Downstream` → `[ResponseCache(Duration = N)]`;
  - `Client` or `ServerAndClient` → `Location = ResponseCacheLocation.Client`;
  - `Server` or `None` → `Location = ResponseCacheLocation.None`.
  - Each writes the `Cache-Control` MVC 5 sent for that location.
- **`NoStore`** and **`VaryByHeader`** keep their names, since both set response headers. **`VaryByParam`** keyed the
  server copy only, and goes. `Duration` is written only when the response is cached.
- **Left:**
  - `CacheProfile`, `SqlDependency`, `VaryByCustom`, `VaryByContentEncoding`, and positional arguments;
  - a `Location` from a variable;
  - a cacheable attribute with no `Duration`, which ASP.NET Core refuses at startup.
- **`using System.Web.UI;`** (for `OutputCacheLocation`) goes when the file names none of that namespace's common
  types.

## Consequences

- **Eval against the ADR 0183 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `bonobo-git-server` goes from 22 to 18 distinct errors: `ValidationController`'s
    `[OutputCache(Location = None, NoStore = true)]`, and its `System.Web.UI` using.
  - `ucd-purchasing` goes from 14 to 12: `StatsController`'s four-hour cache.
  - `nuget-gallery` takes one more step (three attributes in its web project, whose build stops earlier).
- A page MVC 5 served from its server copy for N seconds is now rebuilt on each request that reaches the app. The
  headers, and so what browsers and shared caches keep, are as before.
