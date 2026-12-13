# Compiles but broken: a request that used to fail now quietly succeeds

> **Approved by the owner on 2026-12-11** for the site's second "compiles but broken" example (issue #3), and published in
> quelvo-site's problem section (`src/data/missing-id.ts`). Change the text here first, then copy it there
> ([ADR 0050](../decisions/0050-case-studies.md)). Every number and response below comes
> from a real CI run, listed under [Sources](#sources). The app is Marlowe Fleet, one of the synthetic apps invented for
> Quelvo's tests (quelvo-corpus `synthetic/fat-controller-app`): no customer's or third party's code.

## The request

Marlowe Fleet is an ASP.NET MVC 5 app on .NET Framework 4.8. One of its actions loads a work order by id:

```csharp
public JsonResult Get(int id)
```

A signed-in user's recorded session includes `GET /WorkOrders/Get` with **no id**, the kind of malformed request a
stale link, a script or a probe sends.

## What the migrated app did

The app was migrated to ASP.NET Core on .NET 10 by Quelvo's codemods. It built with no errors. Then the recorded session
was replayed against both apps, each on its own copy of the database, with stand-ins for the services the app calls
(sign-on, error reporting, mail):

| | Legacy (MVC 5) | Migrated (ASP.NET Core) |
|---|---|---|
| Status | **500** | **200** |
| Body | an error page: "The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32'…" | `{"success":false,"message":"Work order not found."}` |
| Error reported to the platform (in this run) | yes | **no** |
| Error mail to the systems team (in this run) | yes | **no** |

Nothing in the build, the compiler or the code review says anything is wrong. The migrated action is the same code.

## Why

MVC 5 refused to call an action when a parameter of a non-nullable simple type (`int`, `DateTime`, …) had no value in
the request: it threw, so the request failed. What happened next depended on the app's error settings: with custom
errors off, as in this run, the platform's error report and ELMAH's mail went out; with them on, as in production,
MVC 5's error page answered and nothing was reported. Either way, the request failed.

ASP.NET Core binds the missing value as the type's default, `0`, and calls the action. Here, `0` matched no work order,
so the action answered "not found" with a 200. Elsewhere, a `0` can match a real record, or be written somewhere. Either
way, a request that used to fail loudly now succeeds silently, and the team stops hearing about it.

## What Quelvo did about it

- **Replay found it.** The first legacy-against-migrated run reported it as a meaningful difference: the status, the
  body, and the two side effects that went missing (the error report and the mail).
- **The migration now keeps MVC 5's behaviour.** Quelvo adds a small filter to the migrated app that fails a request
  missing a required parameter, with MVC 5's own message (ADR 0191). The app's error handling then treats it as before:
  MVC 5's error page and handling, which Quelvo also carries over (ADR 0192).
- **Replay confirmed it.** The same recorded session against the fixed migration: 10 of 10 requests with no meaningful
  difference.

## Sources

- **The legacy and migrated responses and side effects above:** quelvo-corpus Actions run 48774100406, job
  "Fat-controller app, replay the signed-on session with stubs against legacy and quelvo-migrated (.NET 10)"
  (149949861485). It reported 13 meaningful differences, 5 of 10 requests without one. The legacy side had custom errors
  turned off, so its error page was the detailed one.
- **After the required-parameter fix:** run 48778909495. The request fails on both sides, and both report it.
- **The clean result:** run 48784063327, job 149985191983. 10 of 10 requests without a meaningful difference, both sides
  with their published error settings.
- **The fixes:** quelvo #277 (ADR 0191) and #278 (ADR 0192).
