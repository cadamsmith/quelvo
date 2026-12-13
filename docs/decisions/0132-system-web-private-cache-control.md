# 0132: System.Web's default `Cache-Control: private` in migrated apps

Date: 2026-12-08

## Context

After ADR 0131, the signed-in replay of static-context against its own migration (corpus run 47969353348) still had
3 meaningful `Cache-Control` differences in the recorded run:

- `/Bookings/Day` and `/Bookings/Availability`, two signed-in JSON 200s: legacy sent `s-maxage=0, private`, migrated
  sent nothing.
- The 404 for `/quelvo-recording-marker`: legacy sent `private`, migrated sent nothing.

System.Web's `HttpCachePolicy` defaulted to `private`, so every response the app set no caching on said
`Cache-Control: private`. MVC added `s-maxage=0` once an action had run. ASP.NET Core sends no `Cache-Control` unless
something sets one. A 200 without it can be stored by a shared cache (RFC 9111 section 3), so a proxy may now store a
signed-in page.

Web API 2 on System.Web needed checking before the fix applied there too. The read-only API's legacy recording (same run,
artifact `recording-read-only-api`) has `Cache-Control: private` on 7 of its 8 Web API responses. The eighth,
`/api/v2/lanetariffs/search`, returns a hand-built `HttpResponseMessage` with buffered `StringContent`, and sent
`no-cache`, `Pragma: no-cache` and `Expires: -1`.

The fix also has to pass replay's own rule. ADR 0131 classed `Cache-Control` as harmless only when the migrated response
could never be reused without asking the server. On a 200, though, legacy `s-maxage=0, private` and migrated `private`
are the same to every cache: a shared cache may store neither, and a browser may reuse either on its own heuristic
(`s-maxage` applies to shared caches only). A replay test showed the rule classed that pair as meaningful.

## Decision

- **`global-asax-program` adds a middleware to Program.cs** that sets `Cache-Control: private` when headers are sent
  and the response has no `Cache-Control`. It does this for every app it writes a Program.cs for: MVC, Web API, or both.
  - It is placed after `UseStaticFiles` and `UseBundling`, which short-circuit, so static files and bundles keep their
    own caching. IIS served static files without `private`, and System.Web.Optimization set the bundle's own.
  - It is placed before `UseRouting`, so a 404 for a URL with no route gets it too.
  - Anything that sets its own header keeps it: antiforgery's `no-cache, no-store`, `[ResponseCache]`, an action's
    own header.
- **Web API's buffered `HttpResponseMessage` case is not reproduced.** It gets `private` where legacy sent `no-cache`.
  Before this change it got nothing, which was already meaningful. The `global-asax-to-program` recipe names the
  hand step.
- **Replay's `Cache-Control` rule now compares reuse with legacy, not with "never".** `Cacheability` says whether a
  cache may reuse a response without asking the server: never, on its own heuristic (no lifetime given), or for a
  stated lifetime (`max-age`, `s-maxage`, `Expires`). A difference is harmless when the migrated response is stored by
  no wider a set of caches and is either never reused, or reused heuristically where legacy could be reused too. A
  stated lifetime where legacy had none stays meaningful (legacy `private` against migrated `private, max-age=600`), and
  so does the existing test of `public` against an `Expires` an hour away.

## Consequences

- Codemod tests: the before/after fixture (static files and bundles), the order of static files, the middleware and
  routing, and a Web API-only app.
- Replay tests: `s-maxage=0, private` against `private` is harmless; `private` against `private, max-age=600` is
  meaningful. Every ADR 0131 case keeps its classification.
- Kestrel check of the migrated static-context (no database): the 404 for `/quelvo-recording-marker` now has
  `Cache-Control: private`; `/bundles/app` keeps `no-cache`; `/Content/site.css` has none, as IIS sent; the sign-in
  page and the sign-in redirect keep antiforgery's `no-cache,no-store`.
- Eval: results identical to the baseline (0 regressions, 0 better, 0 new).
- Expected on the corpus replay: the 3 meaningful `Cache-Control` differences become harmless. The 404's body and
  Content-Type remain, for the next slice.
- eShop MVC's accept file has a `Cache-Control: private` rule whose reason ADR 0131 flags as conflicting. It stays
  until that job's quelvo pin moves, which comes with the next slice.

## Result

quelvo-corpus #48 moved the `replay-migrated` and eShop replay pins to ff53f0b (this ADR and ADR 0133). In corpus run
48010003122, static-context's 3 meaningful `Cache-Control` differences are gone in the recorded run, and nothing new
appears. eShop MVC's replay stays clean. Its `Cache-Control: private` rule stays, because the hand migration sends no
`Cache-Control` on those 200s. Its reason now says so, and that the app has no sign-in, in place of "no shared cache
stores either in practice". Its Pragma, "Object moved" body and redirect Content-Type rules were removed, since replay
classes those as harmless itself (ADR 0131). Accepted differences went from 88 to 48.
