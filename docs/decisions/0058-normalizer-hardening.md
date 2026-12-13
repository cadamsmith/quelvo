# 0058: Noise narrowed to what the run generated; framework cookie renames paired; reordered JSON arrays reported once

Date: 2026-12-01

Amends [0028](0028-diff-engine.md) and extends [0034](0034-local-date-time-normalizer.md).

## Context

The "Normalizers" item on Milestone 1 (#2) asks for ordering and cookie-name normalizers, and for hardening the
timestamp, GUID and antiforgery normalizers. ADR 0028 left four gaps:

- **Timestamps and GUIDs:** any change of an ISO date, `/Date(ms)/` or GUID was harmless, in responses and in database
  rows. A migrated app that stored the wrong date, or showed the wrong item's id, was not caught.
- **Cookie names:** a renamed session cookie (`ASP.NET_SessionId` against `.AspNetCore.Session`) was two meaningful
  diffs, one cookie missing and one new, and its attributes were never compared.
- **Ordering:** a JSON array with the same items in another order was one diff per moved item.
- **Antiforgery:** the token field was only found as `name="__RequestVerificationToken"` followed by
  `value="…"`, in double quotes.

## Decision

**Timestamps: only moments of the run.** `TimestampNormalizer` takes ADR 0034's rule:

- A value counts as noise only if it falls between 5 minutes before the normalizer was created and 1 minute after the
  moment it is checked.
- A value with `Z` or an offset, and `/Date(ms)/` (milliseconds since the epoch in UTC), is one instant.
- A value without an offset counts if either its UTC or its local reading is in the run. A database `datetime` and a
  `DateTime` of unspecified kind carry no zone, and the app and the replaying machine may disagree on one.
- A value without a fraction stands for its whole second.
- Anything else, such as a stored order date, stays a real difference. That includes the same stored instant written
  in a new format, such as `/Date(ms)/` becoming ISO: a JavaScript client breaks on that change. Inside the run, the
  format change is still harmless.

**GUIDs: data if the recording has seen them.** `GuidNormalizer` takes the GUIDs found anywhere in the recording,
in request paths, headers and bodies and in response headers and bodies (`GuidNormalizer.FoundIn`). Those stay
literal: they are ids the app was given or already held, so a change is meaningful. A GUID the recording has never
seen, such as a new row's id or a correlation id, is noise as before. `quelvo replay` passes its recording.
`CreateDefault` without a recording keeps the old behaviour.

**Cookie names: framework roles, one to one.** `HeaderComparer` matches `Set-Cookie` by exact name first. Only a
cookie with no same-name partner is then paired with the other side's cookie of the same framework role, and only
when each side has exactly one such cookie left:

| Role | Legacy | ASP.NET Core |
|---|---|---|
| session | `ASP.NET_SessionId` | `.AspNetCore.Session` |
| sign-in | `.ASPXAUTH`, `.AspNet.ApplicationCookie` (OWIN) | `.AspNetCore.Cookies`, `.AspNetCore.Identity.Application` |
| antiforgery | `__RequestVerificationToken`, `__RequestVerificationToken_<suffix>` | `.AspNetCore.Antiforgery.<suffix>` |

- A paired cookie is one diff, with the field `header Set-Cookie <legacy> → <migrated>`. Each side's value is the
  cookie's name, then its attributes.
- If only the name changed, the diff is harmless. Different attributes are meaningful.
- Same-name cookies keep the field `header Set-Cookie <name>`, so existing accept rules still match.
- An app's own cookies are never paired, and no names are matched by similarity.

**Ordering: one diff, still meaningful.** Two JSON arrays of the same length are first compared as multisets of
canonical items:

- noise normalized per side
- property order ignored
- numbers compared by value

If the items are the same but the order differs, the result is one meaningful diff at `<path> (order)`, such as
`body $.items (order)`. It is not harmless: order can be behaviour, and a sort lost in migration shows up exactly this
way. An accept rule can accept it per app. Arrays with different items are compared by position, as before.

**Antiforgery: any attribute order and either quote.** The normalizer finds each `<input>` whose `name` is exactly
`__RequestVerificationToken`, in double quotes, single quotes or no quotes, and replaces its `value`, wherever the
attributes sit. Cookie values were never compared, and renamed antiforgery cookies are paired above.

## Consequences

- **Gate on real data:** five stored CI results from quelvo-corpus run 46357508389 were diffed again with these rules
  and with `main`'s, each with its normalizer clock set to that run's own window (eShop MVC legacy vs migrated, the
  static-context app's sign-in runs, the fat-controller app's stub runs). Every response, header and side-effect diff
  kept its class. The 7 stored database diffs were judged again from their stored values and kept theirs too; the
  rows were not paired again, because a result does not keep the full database state. The re-diff ran offline in
  UTC, not through `quelvo replay`. Every clean run stayed clean, and the changed stub
  run still has exactly its 2 meaningful diffs.
- Expect some differences that used to be noise to become meaningful on a new app:
  - expiry times an hour or a day ahead in a body
  - dates computed from "now", such as "due in 7 days"
  - a GUID the recording saw that one side regenerates

  Each is either a real difference or one for the app's accept file.
- A result cannot be re-diffed later with these rules unless the clock is set to the run's own window. `quelvo report`
  does not re-diff, so nothing in the product depends on that.
- Still not covered:
  - reordered HTML, such as table rows or `<option>` lists, which shows as one region per moved row
  - GUIDs in the 32-digit `N` format
  - an antiforgery token outside an `<input>`, such as a `<meta>` tag or a JSON body
  - Web Forms ViewState and event validation, a separate item on #2
