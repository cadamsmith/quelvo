# 0122: Session keys typed from their reads, stored as JSON when not int or string

Date: 2026-12-07

## Context

This is static-context slice 6 (ADR 0121). `session-typed-access` (ADR 0108) moves a key to `ISession` only when
every store of it in a controller has a known int or string type. static-context had two problems with that.
- **Keys it left.** `Session["DisplayName"] = user.DisplayName` stores an entity property, whose type the syntax
  doesn't give. `Session["RecentRooms"]` holds a `List<string>`. Both were left with a note.
- **Code it never read.** The static helpers `Flash` and `CurrentUser` reach the session through
  `HttpContext.Current.Session`, which became `CurrentHttpContext.Value.Session` (ADR 0113). They read it directly or
  through a local (`var session = ... ? CurrentHttpContext.Value.Session : null;`), with keys in `const string` fields.
  Their 5 indexer uses were CS0021, plus 4 more in controllers: 9 errors in the unmasked build.

Every one of those reads says what it expects: `as string` or `as List<string>`. The owner chose to take the type from
the reads and store other types as JSON (owner answer, 2026-12-07).

## Decision

- **A read's `as T` types the key.**
  - `as string` → `String`, `as int?` → `Int32`, and any other `T` → JSON of `T`.
  - A key moves when everything known about it agrees: its typed stores (ADR 0108) and its typed reads. A store of
    unknown type is fine when a read gives the type. If the value is not that type after all: for a string or int
    key the rewritten store fails to compile; for a JSON key the value is serialized as it is, and the read's
    `Deserialize<T>` throws.
  - Reads or stores that disagree (two `as` types, or an int store read `as string`) leave the key, with a note naming
    both.
- **A JSON key:**
  - store → `SetString(k, JsonSerializer.Serialize(v))`;
  - read → `JsonSerializer.Deserialize<T>(GetString(k) ?? "null")`. This is null when the key is missing, as
    `as T` was.
  - The file gets `using System.Text.Json;`. View reads of a JSON key are left.
- **An `as T` read whose type the key has** goes whole: `session["K"] as string` → `session.GetString("K")`.
- **More receivers:**
  - `CurrentHttpContext.Value.Session` anywhere (already an `ISession`);
  - a local set once from it, or from `cond ? it : null`, and never assigned again.

  `SessionID` and `Abandon()` move on these too. `Remove` and `Clear` already exist on `ISession`.
- **Keys** may be a string literal or a `const string` field of the same class. The rewrite keeps the key expression
  as written.

## Consequences

- `quelvo eval --baseline` against the ADR 0121 baseline: 0 regressions and 0 better. static-context stays at 16
  errors. Its error lines in `BookingsController` move by 2 because of two added usings; ADR 0082 classes that as the
  same. The corpus total stays at 170, and the baseline is regenerated.
- The unmasked static-context build (hand stubs as in ADR 0117) goes from 20 errors to 11. All 9 session errors are
  gone, and so are the two "left" notes.
- A scratch ASP.NET Core app running the migrated `RecentRooms` code kept the list across requests, most recent
  first and capped at three: `Hall`, `Studio,Hall`, `Hall,Studio`, `Kitchen,Hall,Studio`, `Garden,Kitchen,Hall`.
- Wide tier, synthetic tree:
  - `session-typed-access` notes go from 4 to 3 alone: RecentRooms is typed, while DisplayName's read is still
    behind `HttpContext.Current` when the codemod runs alone.
  - They go from 2 to 0 in the pipeline.
  - Every other count is unchanged in all three trees, and all pass.
- The `session-typed-access` fixture's `Manifest` key, a `List<string>` read `as List<string>`, now moves as JSON.
  Before, it was the fixture's "left" case.
- A JSON key's value stored as one type and read `as` another gave null before. Now `Deserialize` throws a
  `JsonException` instead.
