# 0108: `Session` keys with a known type move to `ISession`

Date: 2026-12-07

## Context

This is the last slice toward building `synthetic-fat-controller` (ADRs 0103 to 0107). Its last 3 errors were `Session`:
- `VehiclesController` stores `Session["LastVehicleId"] = id` (an `int id` parameter);
- `Views/WorkOrders/Index.cshtml` reads the value back, null-checks it and uses it as a route value;
- `AdminController` returns `Session.SessionID`.

System.Web's session held any object. ASP.NET Core's `ISession` holds bytes, and its extension methods store strings
and ints (`SetString`/`GetString`, `SetInt32`/`GetInt32`). The two are not interchangeable: `GetString` on an int's bytes
is not its text. So a key can move only when the codemod knows what every store puts in it.

In the corpus, outside Web Forms pages (which become Razor Pages separately, ADR 0012), controllers and views use these
keys:
- fat-controller: `LastVehicleId`;
- static-context: `DisplayName` (from `user.DisplayName`) and `RecentRooms` (a `List<string>` read back and changed);
- static-context also calls `Session.Abandon()` once.

`Session_Start` stores already become `context.Session.SetString(...)` (ADRs 0080, 0090). Printed view reads already
become `Context.Session.GetString(...)` (ADR 0044).

The owner chose this approach over a JSON shim for objects (owner answer, 2026-12-07). A shim would change meaning
silently: an in-process session kept the reference, so a list changed after it was stored was saved.

## Decision

- **A new project codemod, `session-typed-access`,** runs after `view-request-members` and before
  `child-action-view-component`. It touches only these:
  - a controller's own `Session` (bare in an instance member, or `HttpContext.Session`, in a `*Controller` class
    that does not declare its own);
  - a view's `Session`, unless the view declares its own.
- **A key's type** comes from every store of it in the project:
  - `Session["K"] = v;` where `v` is a string or int literal, an interpolated string, text joined to a string
    literal, or `x.ToString()`;
  - a parameter, or a local never assigned again, declared `int` or `string` (or `var` set to one of those);
  - a `SetString`/`SetInt32` call already in the project.
  - `int?` is not an int: `SetInt32` cannot store null.
- **A typed key** moves:
  - stores become `HttpContext.Session.SetInt32("K", v)` or `SetString`;
  - reads become `GetInt32("K")` or `GetString("K")`, which return null when missing, as before. In views they are
    written in full as `Microsoft.AspNetCore.Http.SessionExtensions.GetInt32(Context.Session, "K")`, in parentheses
    after `@`;
  - a view's `Context.Session.GetString("K")` from ADR 0044 becomes `GetInt32` when the key is an int;
  - `using Microsoft.AspNetCore.Http` is added to changed C# files.
- **Left whole, with a note:**
  - a key with any other store, both types, or no store in the project;
  - a key read in a comparison with anything but `null`, because the object comparison was by reference;
  - a key that is not a string literal.
  - The codemod never types a key from some of its stores and leaves the rest.
- **Members:**
  - `Session.SessionID` → `Session.Id`. Inside `new { Session = Session.SessionID }`, only the value changes.
  - `Session.Abandon()` → `Session.Clear()`. That empties the session; it does not end it or change its ID.
  - `Remove` and `Clear` keep their names.
- **Setup.** When it changes something and the project has no `AddSession(`, a note says to add it, because `ISession`
  throws without it.

## Consequences

- `quelvo eval --baseline` against the ADR 0107 baseline: 0 regressions and 1 better.
  - **`synthetic-fat-controller` builds:** 3 errors → 0.
  - `synthetic-static-context` changes one file (`Abandon` → `Clear`), and its errors are unchanged.
  - The corpus total goes from 198 to 195, and the baseline is regenerated.
- A scratch .NET 10 app used fat-controller's generated session setup (`AddSession` with the `ASP.NET_SessionId`
  cookie):
  - one request stored `SetInt32` from an action;
  - the next request's view read it back with the generated `SessionExtensions.GetInt32(Context.Session, ...)`;
  - the route value came out as `/Vehicles/Details/41`;
  - before the store, the read was null;
  - `Session.Id` stayed the same across requests once something was stored.
- Wide tier: synthetic changes 2 projects, alone and chained; NuGetGallery and eShopModernizing change nothing. All
  three pass. The chained run has 2 notes: static-context's `DisplayName` and `RecentRooms`. The alone run has 2 more,
  "session is not set up", because `global-asax-program` has not written `AddSession` there yet.
- ADR 0044's note asking for a `SetString` writer is now stale for keys this codemod types as int.
