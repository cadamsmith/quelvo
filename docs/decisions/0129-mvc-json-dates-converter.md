# 0129: MVC 5 Json() dates through a generated System.Text.Json converter

Date: 2026-12-07

## Context

The signed-in replay of static-context against its own migration (ADR 0127) found one difference that a client reads
as data. `/Bookings/Availability` returns `Json(rows)`. MVC 5 wrote its dates with JavaScriptSerializer as
`"\/Date(1899021600000)\/"`, and the migrated app writes `"2030-03-06T10:00:00"` (6 values). `global-asax-program`
only noted this.

There are three ways to match it:
- Json.NET via `AddNewtonsoftJson` with `MicrosoftDateFormat`. That adds a package and changes every other
  System.Text.Json default the app already relies on. It also gets the same unspecified-kind date wrong as
  ADR 0121 did.
- A converter on each action. That means rewriting every `Json(...)` call.
- One `JsonConverter<DateTime>` in the `AddJsonOptions` block that `global-asax-program` already writes to keep
  PascalCase names.

Web API 2 wrote ISO 8601 dates through Json.NET. In ASP.NET Core, MVC and API controllers share one
`JsonSerializerOptions`, so a global converter would fix MVC `Json()` dates but break Web API ones.

## Decision

- When the project has MVC `Json(...)` or `new JsonResult` results and no Web API (no `HttpConfiguration` setup and no
  `ApiController` subclass), `global-asax-program` does three things:
  - adds `options.JsonSerializerOptions.Converters.Add(new MvcJsonDateConverter())` to the `AddJsonOptions` block;
  - writes `MvcJsonDateConverter` after `app.Run()` in Program.cs;
  - adds a note saying what the converter covers.
- The converter uses JavaScriptSerializer's own arithmetic: `(value.ToUniversalTime().Ticks - 621355968000000000) / 10000`.
  - A `DateTime` of unspecified kind (EF6's) is taken as the server's local time, as before. This closes for `Json()`
    the gap that ADR 0121 had to leave open for Json.NET.
  - It writes the value raw, as `"\/Date(ms)\/"`, so the bytes match legacy, escaped slashes included.
  - System.Text.Json uses it for `DateTime?` too.
- `Read` accepts `/Date(ms)/`, with or without an offset suffix, as a UTC `DateTime`, and otherwise ISO 8601. A
  `[FromBody]` date keeps working whichever form a client sends.
- When the app also has Web API, dates stay ISO 8601, and a note says why and points to a per-action
  `JsonSerializerOptions`. With camelCase Web API, the existing casing note stands.

## Consequences

- static-context's migrated Program.cs now gets the converter. A scratch run of the emitted class wrote
  `"\/Date(1899021600000)\/"` for the recorded `2030-03-06 10:00` on a UTC clock, the same bytes as the legacy recording.
  It read both forms back. On a UTC-6 clock it shifted the unspecified date by 6 hours, as JavaScriptSerializer did.
- Corpus CI (quelvo-corpus #45, run 47913400624, quelvo at 06622e0): the 6 `/Bookings/Availability` date differences
  are gone in both replays, and nothing new appears. Meaningful differences go from 77 to 71 (recorded run) and from
  40 to 34 (scripted run).
- Eval: no changes against the baseline (0 regressions, 0 better). Every entry that built before still builds.
- `DateTimeOffset` is still written as ISO 8601; JavaScriptSerializer wrote its properties as an object. The note names it.
- Other JavaScriptSerializer differences in `Json()` results are not covered: escaping (`<` against System.Text.Json's
  `<`, and non-ASCII text), and whole doubles. Replay reports them if they occur.
- Mixed MVC and Web API apps still need a hand step for MVC dates.
