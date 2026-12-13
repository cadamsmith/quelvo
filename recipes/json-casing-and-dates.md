# JSON casing, dates and decimals

## Detect

- Web API 2 controllers (`Microsoft.AspNet.WebApi`, finding `QV1005`) or MVC actions returning `Json(...)`.
- JavaScript reading PascalCase properties (`data.CustomerName`).
- `"/Date(1700000000000)/"` strings in recorded responses.

## Steps

1. Decide per API: keep the old wire format (safest for a migration) or change it deliberately with the clients.
2. To keep PascalCase, set `JsonSerializerOptions.PropertyNamingPolicy = null` (and the dictionary key policy).
3. To keep legacy dates or decimal formatting, add converters, or use Newtonsoft.Json via `AddNewtonsoftJson()` with matching settings.
   For MVC `Json()` dates, `global-asax-program` does this when the app has no Web API: it writes a
   `MvcJsonDateConverter` into Program.cs that writes `"\/Date(ms)\/"` with JavaScriptSerializer's arithmetic and reads
   either form ([ADR 0129](../docs/decisions/0129-mvc-json-dates-converter.md)). With Web API, which wrote ISO 8601
   through the same options, it leaves dates alone and adds a note: give the MVC action its own `JsonSerializerOptions`.
4. Make the choice global in `Program.cs`, not per action.
5. `JavaScriptSerializer` (`System.Web.Script.Serialization`) is gone. The `javascriptserializer-to-newtonsoft` codemod
   turns `Deserialize<T>` into `JsonConvert.DeserializeObject<T>` and adds the package
   ([ADR 0093](../docs/decisions/0093-javascriptserializer-to-newtonsoft.md)). It turns `Serialize(x)` into
   `JsonConvert.SerializeObject` with `MicrosoftDateFormat`, `DateTimeZoneHandling.Utc` and `EscapeHtml`
   ([ADR 0121](../docs/decisions/0121-javascriptserializer-serialize-settings.md)), with a note naming what still
   differs (see the gotcha below).
6. A custom result class (a `JsonNetResult : ActionResult` writing Json.NET text) overrode
   `ExecuteResult(ControllerContext)` and called `Response.Write`. The `action-result-execute` codemod makes it
   `async Task ExecuteResultAsync(ActionContext)` with `await response.WriteAsync(...)`, and adds System.Web's
   `; charset=utf-8` to its literal content type
   ([ADR 0120](../docs/decisions/0120-action-result-execute-async.md)). Results that use the output stream, `End()` or
   another result are left for a hand port.

## Gotchas

- **Casing:** ASP.NET Core defaults to camelCase; old Web API returned PascalCase. JS reading `data.CustomerName` gets `undefined`, with no server error.
- **Dates:** `"/Date(1700000000000)/"` becomes ISO 8601 unless the converter above is in place. `DateTimeOffset` is ISO 8601 either way; JavaScriptSerializer wrote it as an object.
- **Decimals:** `"12.50"` becomes `12.5`.
- **Bare strings:** a Web API 2 action returning `string` produced a quoted JSON string (or XML). ASP.NET Core writes it as `text/plain` unless the client asks for JSON. `quelvo scan` flags these as `QV2003`. Return a typed result, or `Content(text, "application/json")` when the string already holds JSON.
- System.Text.Json is stricter than Newtonsoft.Json on input too: case sensitivity, comments, trailing commas, numbers in strings.
- Null handling, enum serialization and reference loops also differ.
- **`object` slots after `JavaScriptSerializer`:** in a `Dictionary<string, object>`, JavaScriptSerializer gave `int`
  or `decimal`, `ArrayList` and `Dictionary<string, object>`; Newtonsoft.Json gives `long` or `double`, `JArray` and
  `JObject`; System.Text.Json gives `JsonElement` for everything, so even `value is bool` turns false. Tests on those
  types compile and quietly stop matching.
- **`JavaScriptSerializer.Serialize`** wrote dates as `"\/Date(ms)\/"` (UTC, no offset) and escaped `< > & '` as `\u003c` and so on.
  Pages that embed the JSON in a `<script>` relied on that escaping. Json.NET with the codemod's settings matches
  that except in three ways:
  - a `DateTime` of unspecified kind (EF6's) is no longer converted from the server's time zone, so it shifts on a
    server not on UTC;
  - `"` in a string is written as `\u0022`, not `\"`;
  - a whole `decimal` or `double` is written as `12.0`, not `12`.
- **Synchronous writes:** Kestrel refuses them by default. A result ported as a synchronous `ExecuteResult` that writes
  the body compiles, then throws on its first request.
- **GET:** MVC 5's `Json(data)` refused GET requests unless given `JsonRequestBehavior.AllowGet`; ASP.NET Core answers
  GET with no opt-in. `mvc-api-moves` drops `AllowGet` from a controller's `Json(data, ...)` call
  ([ADR 0092](../docs/decisions/0092-json-allowget-dropped.md)). It leaves `DenyGet`, three-argument overloads and
  `new JsonResult { JsonRequestBehavior = ... }`. An action that relied on refusing GET (against JSON hijacking) needs
  `[HttpPost]` to keep refusing it.
- Dates and numbers formatted with a culture into strings (in JSON or HTML) change too, because .NET 10 takes
  culture data from ICU: see [icu-culture-formats](icu-culture-formats.md).

## Verify

- Replay diffs JSON bodies; casing, date and decimal changes are **meaningful** diffs and must never be normalized away.
- Check casing on the raw body. PowerShell's `ConvertFrom-Json` reads properties case-insensitively, so a PowerShell
  smoke test passes with either casing.
- This is the textbook "compiles but broken" bug, so keep the example for reports and marketing (with real numbers only).
