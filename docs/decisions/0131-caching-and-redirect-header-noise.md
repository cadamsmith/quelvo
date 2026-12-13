# 0131: Caching, redirect and charset header differences classed by what they mean

Date: 2026-12-07

## Context

After ADR 0130, the signed-in replay of static-context against its own migration (corpus run 47966618641) still had
67 meaningful differences in the recorded run and 30 in the scripted one. Most are headers that System.Web and
ASP.NET Core set differently by default:

- `Cache-Control` (14 recorded). `private` or `s-maxage=0, private` became `no-store, no-cache` on every page with an
  antiforgery token and on the redirects. The bundle's `public` became `no-cache`. Three responses (two signed-in
  200s and a 404) had `private` and now have nothing.
- `Pragma: no-cache` added (10). ASP.NET Core sends it with `no-store, no-cache`.
- `Vary: Accept-Encoding` dropped (8). IIS added it for its compression.
- `Content-Type` (6). Four are the `text/html` of System.Web's "Object moved" body on a 302, where ASP.NET Core
  sends no body. Two are `; charset=utf-8` left out of `text/plain` and `text/javascript`.
- `Accept-Ranges: bytes` added (1), on the bundle.
- The redirects' "Object moved" body (4 `body` diffs).

The eShop MVC replay accepts most of these in its accept file, one rule per header. A rule there has to be written for
each app, and a header-wide rule such as "any legacy `private`" also accepts the cases that matter. Replay should not
leave every app to rediscover what HTTP already defines. It also has to stay vendor-neutral: the rules must come from
HTTP semantics, not from what ASP.NET Core happens to send.

## Decision

`HeaderComparer` now sees both responses, status and body included, and classes these as harmless:

- **Cache-Control**, when the migrated response is cached no more widely: no wider a set of caches may store it (none,
  then only the browser's, then shared ones, per RFC 9111 section 3, so a 302 without lifetime or Expires is stored by
  none), and no cache may reuse it without asking the server. Fewer cache hits change speed, not what a user sees.
  `private` → `no-cache` stays meaningful (a shared cache may now store it). So does `private` → nothing on a 200,
  because a proxy may now store a signed-in page.
- **Pragma**, when every side that sends it also sends Cache-Control. HTTP/1.1 caches ignore it then, and
  Cache-Control is compared on its own. Without Cache-Control, `Pragma: no-cache` counts as `no-cache` in the model
  above.
- **Vary**, when no cache may store the migrated response. Replay asks for compressed responses and the handler
  decompresses them, which strips `Content-Encoding`, so "the migrated app does not compress" cannot be checked.
  `Vary` on a stored response (the bundle's `User-Agent`) stays meaningful.
- **Accept-Ranges**, always (added to the harmless set). The recorded requests are sent and their bodies compared.
- **Content-Type with only a charset left out**, when the charset reads ASCII as ASCII (utf-8, us-ascii, iso-8859-1,
  windows-1252) and the body without it is ASCII. A non-ASCII body stays meaningful: a reader may decode it otherwise.
- **The body and Content-Type of the same redirect**: both sides answer with the same 301, 302, 303, 307 or 308.
  A browser follows `Location`, which is still compared, and never shows the body. This is applied in
  `NormalizingDiffEngine.Compare`, not in `CompareBodies`, because written files share that method and have no status.

## Consequences

- Re-classifying run 47966618641's saved responses with these rules: recorded run 67 → 30 meaningful (headers
  44 → 10, bodies 23 → 20), scripted run 30 → 15 (headers 20 → 5, bodies unchanged at 10). The headers left: the 3
  missing `Cache-Control: private` (two signed-in 200s and the recorder's 404 marker), the 404 marker's missing
  Content-Type (it has no body), `Vary: User-Agent` on the bundle, the sign-in redirect's `%2f` → `%2F` (#99 is
  proposed), and cookie SameSite.
- Static-context's replay gets an accept file for the ones that are fine for that app, as eShop has. The 404 marker
  stays meaningful: it is the app's 404 page, which System.Web filled in and the migrated app leaves empty.
- The 3 missing `private` headers are a real difference: System.Web sent `Cache-Control: private` by default.
  Restoring that default in the migrated app is a deterministic fix for a later slice.
- Re-classifying the eShop MVC replay of run 47969353348 with its accept file: no header difference is left
  meaningful. Its Pragma rule, its "Object moved" body rule and its redirect Content-Type rule now match nothing and
  will report as unused once that job's quelvo pin moves; they can then be removed. Its `Vary` rule still accepts 14
  (those responses can be stored), and its `Cache-Control: private` rule still accepts 9. That rule's reason ("no shared
  cache stores either in practice") conflicts with this ADR's view of a 200 without `private`; reconcile them when
  the eShop pin moves.
- Harmless diffs carry no reason. These rules are explained here and in the code.

## Result

quelvo-corpus #47 moved the `replay-migrated` pin to this change and added static-context's accept file. Corpus run
47969353348 matched the re-classification exactly. Recorded: 24 meaningful, 6 accepted, 113 harmless (was 67
meaningful), and 4 of 14 requests now have no meaningful difference. Scripted: 14 meaningful, 1 accepted, 57 harmless
(was 30 meaningful). Left meaningful in both runs: the 3 missing `Cache-Control: private`, the 404 marker's
Content-Type, and markup (bundle `?v=` hashes, client validation attributes). The scripted run starts signed in, so it
never uses the 3 rules for the redirect and the cookies. They report as unused there.
