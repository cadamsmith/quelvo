# 0133: Form helpers as MVC 5 rendered them, and DragonBundles' asset versions as noise

Date: 2026-12-08

## Context

After ADR 0132, the markup was the main source of meaningful differences left in static-context's signed-in replay
against its migration (corpus run 47969353348). The recorded run had 24 meaningful differences: 12 in page markup,
6 on the sign-in page's inputs, 3 for `Cache-Control` (ADR 0132), and 3 elsewhere. Reading the saved bodies:

- **Bundle and stylesheet versions** (12, two on every page). Legacy's `?v=` values were already normalized: System.Web.Optimization's 43-character
  base64url hash. The migrated side's are DragonBundles' 8 hex digits (`/bundles/jquery?v=fc9a93dd`), which the
  cache-buster normalizer left alone because it wants 16 characters or more.
- **Client validation attributes** (3 per sign-in page, 2 sign-in pages). The migrated inputs had `data-val`
  attributes and empty `<span class="field-validation-valid">` messages. The legacy app's Web.config sets
  `ClientValidationEnabled` and `UnobtrusiveJavaScriptEnabled` to `false`. `webconfig-to-appsettings` already noted
  that ASP.NET Core validates on the client by default and named the setting to change, but left it as a hand step.
- **A check box's hidden `false` input.** MVC 5 rendered it right after the check box. ASP.NET Core renders it at the
  end of the form by default. Replay already classes a hidden input that moved within its form as harmless, so this was
  never counted. It still changes the page's DOM, which a script that walks siblings would notice.
- **The antiforgery token's position.** ASP.NET Core's `Html.BeginForm` renders the token at the end of the form and
  skips the view's own `@Html.AntiForgeryToken()`. It is a hidden input in its own form, so it was already harmless.
- **`/bundles/app`'s body.** DragonBundles minifies each file separately and joins them with `;` and a line break, then
  appends `//# sourceMappingURL=app.map`. System.Web.Optimization's Release output was one line with no source map.
  Neither can be changed through DragonBundles' options.
- **The 404 for `/quelvo-recording-marker`.** This request comes from the corpus harness (`wait-recording.ps1` sends it
  to flush the recorder), not from a user. Its legacy body is System.Web's detailed error page only because
  `replay-migrated.ps1` sets `customErrors mode="Off"` on the legacy copy. ADR 0131 called it "the app's 404 page". That
  was wrong: this app defines no 404 page, and production's `customErrors` would not show the detailed one.

## Decision

- **`global-asax-program` adds `AddViewOptions` for an MVC app with views:**
  - `CheckBoxHiddenInputRenderMode.Inline` always, as MVC 5 rendered it (for `CheckBoxFor` and for `EditorFor` of a
    `bool`);
  - `ClientValidationEnabled = false` unless the root Web.config's last `ClientValidationEnabled` setting is `true`
    or code sets `HtmlHelper.ClientValidationEnabled = true`. An absent setting counts as off. MVC 5 read it with a
    default of false (`ViewContext.ScopeCache` in AspNetWebStack: `ScopeGet(scope, ClientValidationKeyName, false)`),
    which is why its project templates add it as `true`. ASP.NET Core defaults to on.
  `global-asax-program` runs before `webconfig-to-appsettings`, so it still reads Web.config. A transform that changes the
  setting is not followed.
- **`webconfig-to-appsettings` drops its client-validation note** when Program.cs already keeps it off.
  `UnobtrusiveJavaScriptEnabled=false` alongside client validation that is on keeps the note. MVC 5 then emitted its
  old non-unobtrusive validation script, which ASP.NET Core does not have.
- **The cache-buster normalizer also treats a `v=` value of 8 or more `[A-Za-z0-9_-]` characters as an asset version**,
  but only inside a `<script>` or `<link>` tag. Matching on the tag, not on the value's shape, also covers a hash that
  happens to be all digits. An `<a href="…?v=…">` and a short `v=3` stay real differences.
- **The antiforgery position needs no change.** Replay already compares a form's hidden inputs regardless of their
  place in it.
- **`/bundles/app` stays meaningful.** A rule to ignore line breaks in JavaScript is not safe in general (template
  literals, `//` comments), and accepting the whole body would hide a real script change. Filed as
  cadamsmith/dragon-bundles#140: options to leave out the source map and to join without line breaks.
- **The marker 404's body and Content-Type are accepted in static-context's accept file**, with that reason. The
  migrated app does not try to reproduce System.Web's developer error page.

## Consequences

- Codemod tests: the view options with Web.config at `false`, ` False `, `true`, ` True `, `yes` and absent (off), and
  with code that switches it on; none for a Web API-only app;
  the before/after fixture; `webconfig-to-appsettings` without its note when Program.cs keeps validation off.
- Replay tests: DragonBundles' versions in `<script>` and `<link>`, an all-digit hash, and the cases that stay as they
  are.
- Kestrel check of the migrated static-context sign-in page against the recorded legacy one: no `data-val` attributes
  or empty validation spans, and the check box's hidden input is inline. What is left is whitespace, the token's place in
  its form (both already harmless) and the asset versions (now normalized).
- Re-classifying run 47969353348's saved responses with the new replay rules: in the recorded run, the 12 version
  differences go and nothing new appears. Together with this ADR's codemod change and ADR 0132's, the recorded run is
  expected to go from 24 meaningful to 3, with the 6 already accepted unchanged (`/bundles/app`'s body and the marker's body and Content-Type), and the marker's
  two to accepted. The scripted run, which also has the marker, is expected to go from 14 to 3 the same way.
- Eval: results identical to the baseline (0 regressions, 0 better, 0 new).
- DragonBundles' bundles are also served without `charset=utf-8`, where System.Web.Optimization sent it: filed as
  cadamsmith/dragon-bundles#141. Replay already classes that as harmless for an ASCII body (ADR 0131).

## Result

Corpus run 48010003122 (quelvo-corpus #48, quelvo at ff53f0b) matched the prediction:

| Run | Meaningful | Accepted | Harmless | Requests with no meaningful difference |
|---|---|---|---|---|
| Recorded | 24 → 1 | 6 → 8 | 113 → 121 | 4 → 13 of 14 |
| Scripted | 14 → 1 | 1 → 3 | 57 → 63 | 7 of 8 |

The one difference left in each run is `/bundles/app`'s body (cadamsmith/dragon-bundles#140). The marker 404's body and
Content-Type are accepted with the reason above. The scripted run starts signed in, so its three sign-in rules still
report as unused.
