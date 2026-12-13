# 0030: Replay keeps cookies per recorded session and fills in each target's own antiforgery token

Date: 2026-11-26

Amends [0026](0026-http-replay-runner.md): the runner now keeps cookies, per recorded session.

## Context

The first replay of the recorded eShop MVC session (#2 status comment of 2026-11-26, cadamsmith/quelvo-corpus#15)
sent every create, edit and delete POST with the redacted `__RequestVerificationToken` and no cookies. Both apps
refused all of them with a 500, so the database comparison saw no writes and proved nothing.

The recording cannot supply what is missing. The recorder always redacts `Cookie`, `Set-Cookie` and any field whose
name contains `token` (ADR 0010, ADR 0023), and a recorded token or cookie would be useless anyway: each belongs to
the app instance that issued it. Each target has to issue its own, as it would for a browser.

What the recording does keep: which requests carried a `Cookie` header (the header is there, with the placeholder
value), which session each request belongs to (`SessionKey`, a keyed hash of the session id), and every request in
order, including the GET of a form page before its POST.

## Decision

- **One cookie jar per recorded session, per pass.** Within one target's pass, each `SessionKey` gets its own jar.
  Requests with no `SessionKey` share one jar, as requests from a single client would. Jars start empty on every pass,
  so nothing carries over from one target to the other.
- **Every `Set-Cookie` a target sends goes into that request's jar.** The jar follows normal cookie rules (domain,
  path, expiry), through .NET's `CookieContainer`; a cookie it will not take is dropped, as a browser would drop it.
- **Cookies are sent only on requests that were recorded with a `Cookie` header**, and then the jar's cookies replace
  the placeholder. A request recorded without one (a script call, the first request of a visit) is sent without
  cookies, as it was. The `HttpMessageHandler` itself still keeps no cookies, so a jar is never shared by accident.
- **Fresh form fields.** For each field in `HttpReplayRunner.FreshFormFields` (by default only
  `__RequestVerificationToken`), the runner remembers the value of the first `<input>` of that name in each text
  response the target sends a session. When a later request of that session has a form body
  (`application/x-www-form-urlencoded`) in which that field's value is the redacted placeholder, the placeholder is
  replaced with the remembered value. Values that were not redacted are sent as recorded, and JSON bodies and headers
  are left alone.
- **No extra requests.** Replay does not fetch a form page on its own. A recorded browser or smoke script loads the
  form before posting it, so the token the post needs comes from a response replay already compares. If no page gave
  the session a value, the placeholder is sent and the request stays "sent with redacted input".
- **Reporting.** `ReplayedExchange.Refreshed` lists the inputs that got a fresh value on **both** targets; they leave
  `Redacted`. An input refreshed on one target only stays in `Redacted`. `ReplayResult.RequestsWithRefreshedInput`
  counts the requests with at least one, and the text output prints it as "with fresh tokens".

## Consequences

- Antiforgery-protected forms can be replayed, so database side effects of POSTs are compared for real. A POST that
  was recorded without a token or a cookie still fails on both sides, as it did when recorded.
- A run with a fresh token still shows `header:Cookie` as redacted input when the request had cookies: the jar
  supplies the target's own cookies, but only the ones this replay saw being set, not whatever else the browser had.
- Sharing one jar between all requests without a `SessionKey` can send a cookie to a request whose original client
  did not have it. The recorder sets `SessionKey` whenever the app uses session state, so this matters only for apps
  without it, where the cookies are the antiforgery cookie and little else.
- Signing in is still open: a recorded login POST has its password redacted, so a session that signs in stays
  anonymous on both targets. That is the "log in per target" half of the auth item in #2, decided separately.
- AJAX antiforgery tokens sent in a header (`RequestVerificationToken`) and Web Forms `__VIEWSTATE` and
  `__EVENTVALIDATION` are not refreshed. The same mechanism can take them (`FreshFormFields` for the Web Forms
  fields), but how a postback compares against a rewritten Razor Page is the "Web Forms replay" item's decision.
- The hidden-input lookup is a regular expression with a one-second timeout, not an HTML parser. A page it cannot
  read in time gives no value; the field stays redacted.
