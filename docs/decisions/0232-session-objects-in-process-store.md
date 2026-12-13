# 0232: Session keys that hold objects go through an in-process store

Date: 2026-12-13

## Context

System.Web's session held objects. ASP.NET Core's `ISession` holds bytes.
- `session-typed-access` (ADR 0108) moves a key to `SetString`/`SetInt32` when every store has one known type.
- It moves a key to JSON when every read says `as T` (ADR 0122).
- Other keys were left, with a note, and did not compile.

Bonobo stores a `CultureInfo` under `"Culture"` from two controllers, and its `AcquireRequestState` (ADR 0231) reads it
back with a cast. JSON would not round-trip a `CultureInfo`, and it would break object identity, which code that
compares a session value by reference relies on.

The owner chose an in-process object store keyed by session id (owner answer, 2026-12-13). InProc, the default, kept
objects in the worker process, so a single-server app loses nothing it had.

## Decision

- **A key `session-typed-access` cannot type goes through a generated `SessionObjects` class**, in the project's root
  namespace. That covers a store whose type it cannot tell, stores of two types, a comparison by reference, and reads
  that disagree.
  - `Session["K"] = v;` becomes `SessionObjects.Set(context, "K", v);`.
  - A read becomes `SessionObjects.Get(context, "K")`, and casts stay as they were.
  - `context` is the receiver's `HttpContext`: a controller's `HttpContext`, a view's `Context`, the `context` parameter
    of ADR 0231's middleware, or `CurrentHttpContext.Value`. A controller's `this.Session` is now a receiver too.
- **The store:**
  - It is a `MemoryCache` of per-session dictionaries, keyed by `ISession.Id`.
  - `Set` also writes an empty entry under the key in `ISession`. That establishes the session, so its cookie goes out
    and its id stays. It also means `Remove`, `Clear`, `Abandon` (now `Clear`) and `Keys` see the key as before: `Get`
    returns an object only while the session has that entry.
  - An entry slides with the session's `IdleTimeout` (`SessionOptions`, read per request; 20 minutes by default), so
    memory is returned when sessions end.
- **Left, with a note:**
  - a key nothing stores;
  - a store that is not a statement of its own (`var x = Session["K"] = v;`, `+=`);
  - a key a view writes;
  - a key read through an `ISession` local, which has no `HttpContext` to pass.

## Consequences

- Like InProc, the store does not survive a restart and is not shared across servers. An app behind a load balancer
  needs sticky sessions, as it did, or a hand-written distributed form.
- An object read or written less often than once per idle timeout can expire while the session is kept alive by other
  requests. Then it reads as missing, as after a session timeout.
- A test compiles the generated store and runs it over ASP.NET Core's `DistributedSession`:
  - an object set in one request is the same object in the next request of that session;
  - another session does not see it;
  - `Remove` and `Clear` hide it.
- `quelvo eval --baseline`: 0 regressions. Bonobo's `"Culture"` goes through the store in both controllers and in
  its `AcquireRequestState` middleware (ADR 0231), seen in its migrated tree.
