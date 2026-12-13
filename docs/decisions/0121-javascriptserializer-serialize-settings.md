# 0121: JavaScriptSerializer.Serialize as Json.NET with matching settings

Date: 2026-12-07

## Context

This is static-context slice 5 (ADR 0120). `MembersController` writes the members list into the page with
`ViewBag.MembersJson = new JavaScriptSerializer().Serialize(rows)`, and the page script reads the
`"\/Date(ms)\/"` values. ADR 0093 left `Serialize` with a note: matching the old format is a decision about the
reader. The CS0234 for `System.Web.Script.Serialization` was in the eval.

The owner was asked twice (2026-12-07).
- First, they chose Json.NET "with the same output", on my claim that settings make dates and escaping match.
- I then checked that claim. It is not fully true, and the owner was asked again, with the differences named.
  They chose settings plus a note.

The differences:
- **Dates.** JavaScriptSerializer wrote `datetime.ToUniversalTime()`. That converts a `DateTime` of unspecified kind,
  which EF6 gives, from the server's local time. Json.NET's `DateTimeZoneHandling.Utc` relabels it as UTC
  without converting.
- **Quotes.** `StringEscapeHandling.EscapeHtml` writes `"` in a string as `"`; JavaScriptSerializer wrote `\"`.
- **Numbers.** Json.NET writes a whole `decimal` or `double` as `12.0`; JavaScriptSerializer wrote `12`.

Evidence: the corpus CI recording (`quelvo-corpus` run 47767343673) holds the legacy `/Members` page.
- Its embedded JSON has dates on whole UTC days, matching the seed dates, so the server was on UTC.
- No string in it contains `"`, and it has no decimals.
- The same four rows, serialized with the settings below in a scratch console app, came out byte-identical to the
  recorded JSON, under `TZ=UTC` and under `TZ=America/New_York`.

## Decision

- `javascriptserializer-to-newtonsoft` turns `x.Serialize(value)` (one argument) into:

  ```csharp
  JsonConvert.SerializeObject(value, new JsonSerializerSettings
  {
      DateFormatHandling = DateFormatHandling.MicrosoftDateFormat,
      DateTimeZoneHandling = DateTimeZoneHandling.Utc,
      StringEscapeHandling = StringEscapeHandling.EscapeHtml,
  })
  ```

  It is written on one line. The receiver may be `new JavaScriptSerializer()` or a local used only for `Deserialize`
  and `Serialize`, under the same rules as ADR 0093.
- Each rewritten call gets a note naming the three differences, so replay or a reviewer checks the reader.
- Left with the old note: `Serialize(value, StringBuilder)`, and a file left whole by ADR 0093's checks.

## Consequences

- `quelvo eval --baseline` against the ADR 0120 baseline: 0 regressions and 1 better. static-context goes from 17
  errors to 16 (the `System.Web.Script` CS0234). The corpus total goes from 171 to 170, and the baseline is
  regenerated.
- The unmasked static-context build (hand stubs as in ADR 0117, now without removing the serializer using) goes from
  21 errors to 20.
- Wide tier: the synthetic tree's `javascriptserializer-to-newtonsoft` changes one more project (1 to 2),
  static-context, with the same note count. Every other count is unchanged in all three trees, and all pass.
- Not covered by the settings or the note: `[ScriptIgnore]` (Json.NET does not read it, and a file naming it still
  names the old namespace, so it fails to compile), and `MaxJsonLength` (JavaScriptSerializer threw past 2,097,152
  characters by default; Json.NET has no limit).
- My status comment on #3 for ADR 0120 said the owner chose "the same output". This ADR records the corrected choice.
