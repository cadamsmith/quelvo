# 0038: Replay signs in to each target with test accounts from a sign-in file, matched to recorded users by their keyed hash

Date: 2026-11-27

Amends [0030](0030-replay-session-continuity.md): a session that was signed in when it was recorded is signed in on
each target too.

## Context

ADR 0030 gave each recorded session its own cookies and a fresh antiforgery token per target, and left signing in
open (the "log in per target" half of the auth item in #2). Two cases fail today:

- **The recording has the login POST.** The recorder always redacts the password, and the user name too unless it is
  allow-listed (ADR 0023). The replayed POST fails on both sides, the session stays anonymous, and every page after it
  is the sign-in redirect on both sides: clean, and meaningless.
- **The recording has no login POST.** A recording made on a staging server often starts with the user already signed
  in. Its requests carry a redacted `Cookie` header and a `UserKey`, and nothing replay can sign in with.

What a recording does keep: `UserKey`, the recorder's HMAC-SHA256 of the signed-in user name under the hash key
(`Quelvo.Recorder:HashKey`, ADR 0023), on every request made while signed in; the form field names of a login POST;
and the session each request belongs to. The person who records sets the hash key, so they can compute the `UserKey`
of any test account. Passwords cannot come from the recording at all, and must never go into it or into a repo.

Central sign-on (a CAS-style server, common in real line-of-business apps) is out of scope here: the login happens on
another server, which replay would have to stand in for. That belongs with the "side-effect stubs" item in #2.

## Decision

- **`quelvo replay --sign-in <file>`,** a JSON file kept with the app's replay script, like the accept file (ADR 0035):

  ```json
  {
    "loginPath": "/Account/Login",
    "userNameField": "UserName",
    "passwordField": "Password",
    "extraFields": { "RememberMe": "false" },
    "hashKeyVariable": "QUELVO_HASH_KEY",
    "users": [ { "userName": "frontdesk", "passwordVariable": "PINECREST_PASSWORD" } ]
  }
  ```

  `loginPath`, `userNameField`, `passwordField`, `hashKeyVariable` and at least one user are required. Secrets are
  never in the file: the hash key and each password are read from the environment variables it names, and a variable
  that is not set is an error before anything is sent. Unknown properties are an error. Comments and trailing commas
  are allowed.
- **Users are matched by `UserKey`.** Replay computes each user's `UserKey` the way the recorder does
  (HMAC-SHA256 of the UTF-8 user name under the UTF-8 hash key, lowercase hex). A recorded user with no entry in the
  file is not signed in, as before.
- **A recorded login is filled in.** A form POST to `loginPath` (path compared without the query, case ignored) gets
  the user's name and password in place of the redacted `userNameField` and `passwordField` values. The user is the
  one named in the body when the name was not redacted, otherwise the `UserKey` of the session's next request that
  has one. Values that were not redacted are sent as recorded. Filled fields join `Refreshed` like a fresh token.
- **A session that is signed in without a recorded login is signed in first.** Before a request whose `UserKey` has
  an entry, when its session is not already signed in as that user in this pass, replay GETs `loginPath` and POSTs it
  back with every hidden input of that page (the antiforgery token, or ViewState on Web Forms), `extraFields`, the
  user name and the password, in the session's jar. These two requests are not compared: they are not in the
  recording. A session stays signed in as that user for the rest of the pass, until a request of another user with
  an entry signs it in as them. A request with no `UserKey` does not sign it out: IIS serves static files without
  forms authentication, so they are recorded without a user in the middle of a signed-in visit.
- **A sign-in succeeds when the response is a redirect (3xx) and sets at least one cookie,** the usual result of
  forms and cookie authentication on both stacks. Recorded and scripted sign-ins are both checked. Every attempt is
  listed in `ReplayResult.SignIns` with its target, user, status and outcome. **A failed sign-in makes the result not
  clean**, since everything after it would be compared signed out.
- **Output.** The text output adds a `Sign-ins:` line with the count that succeeded per target and lists each
  failure; `result.json` gains `signIns`.

## Consequences

- An app with forms or cookie sign-in can be replayed as each recorded role, so the "coverage is per role" problem
  in `docs/architecture.md` can be tested: a lost authorization check shows as a diff instead of two identical
  redirects.
- Each engagement needs a test account per recorded role, with a known password, in the database snapshot replay
  starts from. That ties into the owner decision on where engagements record (#7).
- An app whose sign-in does not redirect, or sets no cookie (a token in a JSON body, Windows auth, a sign-on server),
  is reported as failed sign-ins rather than silently replayed signed out.
- A recorded sign-out followed by a request as the same user, with no login in between, is replayed signed out.
  A real browser cannot do that either: it has to sign in again, and that login is in the recording.
- The success rule is fixed. If an app needs another rule, it becomes a setting then, not before.
- A scripted sign-in changes state the recording did not: the failed-sign-in counter, a "last signed in" column.
  Both targets get the same sign-ins, so the database comparison still pairs them, but a column like that shows as
  a timestamp the normalizers must treat as noise.
