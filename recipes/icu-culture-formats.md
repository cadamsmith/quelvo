# Culture formats come from ICU on .NET 10

## Detect

- `DateTime`, number or currency values formatted with a culture and written into HTML, text, CSV or logs:
  `ToString()` with no format, `ToString(culture)`, `{0:G}`, string interpolation.
- A fixed culture (`<globalization culture="en-US">`) whose output a client, a test or a recording relies on.

## Steps

1. List the values formatted with a culture's default patterns, not an explicit format string.
2. Where the exact text matters, write the pattern legacy's culture used explicitly (en-US `G` was
   `M/d/yyyy h:mm:ss tt`) and keep the culture for the AM/PM designator and separators.
3. Leave values that only people read alone, and list the difference instead.

## Gotchas

- .NET Framework on Windows took culture data from NLS; .NET 5 and later take it from ICU (also on Windows, inferred:
  the eShop CI runs did not show it, because no check reads the exact characters). ICU's en-US time puts a narrow
  no-break space (U+202F) before AM/PM, where NLS put a plain space. Razor then encodes it as `&#x202F;`.
- Nothing fails: the text looks the same in a browser and loose patterns (`*M</span>`) still match.
- The same applies to JSON dates written with a culture and to numbers with group separators; see
  [json-casing-and-dates](json-casing-and-dates.md) for JSON.

## Verify

- Replay compares the exact bytes of the page, so the U+202F shows as a difference; after the fix it does not.
- Seen in the eShop Web Forms migration's session label (fixed) and present in the eShop MVC migration's (not fixed).
