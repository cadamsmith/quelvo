# Exception messages that changed on .NET 10

## Detect

- Tests, smoke checks or recorded responses that compare exception text: error page titles, logged messages,
  error bodies returned by an API.
- Code that branches on `exception.Message` (string matching instead of the exception type).

## Steps

1. Find every comparison of exception text in the app, its tests and its recordings.
2. Compare by exception type where the code can. In checks of an error page, match a pattern both runtimes satisfy
   and note the change beside the check.
3. Teach replay's normalizer the known pairs (below) so a changed message is not reported as a behaviour change.

## Gotchas

- `FormatException` from `int.Parse`, `decimal.Parse` and `Convert.ToInt32`: .NET Framework said
  `Input string was not in a correct format.`; .NET 10 says `The input string 'abc' was not in a correct format.`,
  with the input in it. `*nput string*was not in a correct format.` matches both.
- The status code and the exception type did not change; only the text did. Do not "fix" the app to restore the old
  text.
- Messages that did not change in the eShop migrations: `NullReferenceException`, EF6's
  `Validation failed for one or more entities.` Seen on one pair of apps only; add pairs as migrations find them.
- A status description (`new HttpStatusCodeResult(403, "Supervisors only.")`) was the HTTP reason phrase, not the body.
  ASP.NET Core sends the standard phrase (`Forbidden`), and HTTP/2 sends none. `mvc-api-moves` drops the description
  ([ADR 0104](../docs/decisions/0104-status-description-dropped.md)); a client that read the phrase needs the text in
  the body instead.

## Verify

- The same request gives the same status and exception type on both apps; the error text matches the pattern.
