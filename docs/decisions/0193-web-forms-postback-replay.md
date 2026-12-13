# 0193: Replay refreshes a Web Forms postback for a target that still renders ViewState, and translates it for one that doesn't

Date: 2026-12-12

Amends [0030](0030-replay-session-continuity.md) (fresh form fields), settles the open normalizer consequence of
[0015](0015-webforms-rewrite-keeps-behaviour-not-mechanics.md), and keeps [0023](0023-recorder-scrubbing-policy.md)'s
rule for ViewState as it is.

## Context

"Web Forms replay" on Milestone 2 (#3) asks replay to normalize ViewState and event-validation fields, and to decide
how a recorded postback is compared against a rewritten Razor Page that has neither.

A recorded postback can't be sent as it was recorded to either kind of target:

- **To a Web Forms app** (legacy, or a copy of it), its `__VIEWSTATE` and `__EVENTVALIDATION` are redacted (ADR 0023),
  and a real value would be useless anyway: ASP.NET signs and encrypts them with keys generated on each machine
  (ADR 0065). The target refuses the post with a 500.
- **To a Razor Pages rewrite,** it is the wrong form. In the eShop rewrite (`quelvo-corpus`,
  `eShopMigratedWebForms`, ADR 0015), fields post under the control id (`Name`), not the control-tree name
  (`ctl00$MainContent$Name`). Submit buttons have no name, and every POST must carry an antiforgery token that the
  recording never had.

The owner chose to do this with the [viewstate-reader](https://github.com/cadamsmith/viewstate-reader) package
(ViewStateReader 0.1.0 on nuget.org), and to do the replay side before the recorder decrypts ViewState. #112 was
`proposed`; this makes its replay part milestone work.

## Decision

Decided by the owner: replay side first, viewstate-reader as a nuget.org package. The rules below are the simplest
reading of ADR 0015 and were decided here.

- **A Web Forms postback** is a form POST (`application/x-www-form-urlencoded`) whose body has a `__VIEWSTATE` or
  `__EVENTVALIDATION` field.
- **Each target decides from its own pages.** Within a pass, the session remembers whether the latest HTML page
  (`text/html`) it got with a `<form>` in it carried `__VIEWSTATE`. A script or JSON body that mentions a form
  doesn't count. No flag says which target is a rewrite, so legacy against a legacy
  copy and legacy against a rewrite both work, and so does a rewrite made by anyone (vendor-neutral).
- **A target whose form page had ViewState gets a refreshed postback.** The state fields are replaced as one set from
  that page's hidden inputs: `__VIEWSTATE`, `__VIEWSTATE1` … `__VIEWSTATEn`, `__VIEWSTATEFIELDCOUNT`,
  `__VIEWSTATEENCRYPTED`, `__EVENTVALIDATION` and `__PREVIOUSPAGE`. The recorded pairs of the set are dropped, and the page's are put in place
  of the first. ViewState split across fields can then have a different number of parts than when it was recorded.
  The page is read with `ViewStateFields.FindInputs` from viewstate-reader. Every other field is sent as recorded.
- **A target whose form page had no ViewState gets a translated postback:**
  - the Web Forms fields are dropped: the state set above, `__VIEWSTATEGENERATOR`, `__EVENTTARGET`,
    `__EVENTARGUMENT`, `__LASTFOCUS`, `__SCROLLPOSITIONX` and `__SCROLLPOSITIONY`;
  - a field with a control-tree name posts under the last `$` segment (`ctl00$MainContent$Name` becomes `Name`),
    which is the control id ADR 0015 kept. A named submit button is renamed the same way rather than dropped. The
    form with one button doesn't read it, and a form with several can bind it;
  - the session's antiforgery token (the latest `__RequestVerificationToken` input that target gave it) is added,
    and the session's cookies are sent even when the recorded post had no `Cookie` header, since the token needs
    its cookie.
- **No form page yet in the session:** the postback is sent as recorded, its fields stay redacted, and it counts as
  "sent with redacted input", as ADR 0030 does for a token no page supplied.
- **Reporting.** A state field counts as refreshed on a target that put that page's value in, and also on a target
  that dropped it as a Web Forms mechanic. As before, an input leaves `Redacted` only when both targets handled it.
- **Comparing pages.** A new normalizer, `webforms-state`, removes the hidden `__VIEWSTATE*`, `__EVENTVALIDATION`,
  `__VIEWSTATEGENERATOR`, `__EVENTTARGET`, `__EVENTARGUMENT`, `__LASTFOCUS` and `__PREVIOUSPAGE` inputs, and the
  `<div class="aspNetHidden">` that holds only them. Their values differ on every machine, and a rewrite has none of
  them. A difference that disappears with them is harmless.
- **Not normalized yet:** control names and ids (`name="ctl00$MainContent$Name" id="MainContent_Name"` against
  `name="Name" id="Name"`), the antiforgery input only the rewrite has, and the `__doPostBack` and `WebResource.axd`
  scripts. They stay meaningful until the first eShop Web Forms replay shows how many there are. That run decides
  whether they are mechanics (ADR 0015) or real differences.

## Consequences

- A recorded browser session against a Web Forms app replays its postbacks on both kinds of target. The database
  comparison sees the writes those postbacks make.
- The decoded ViewState is not compared yet. The structural comparison of #112's step 4 waits for the recorder to
  decrypt ViewState inside the app (ADR 0065). Until then, replay only finds the fields; it never decodes them.
- **Known limit:** the last `$` segment collides for controls repeated inside a naming container (a `Repeater` or
  `GridView` row: `ctl00$Main$Rows$ctl01$Qty` and `ctl00$Main$Rows$ctl02$Qty` both become `Qty`). Both pairs are
  sent and the rewrite binds what it can. eShop has none, and a rule waits for an app that does.
- **Known limit:** the form page is the session's latest, not the posted page's. Two tabs, or another page loaded
  between a form and its post, send the wrong page's ViewState, and Web Forms refuses it with a 500. Keying form pages
  by the posted path waits for a recording that does this; eShop's flow is a page, then its post.
- `__EVENTTARGET` is dropped, so a page whose rewrite picks a named handler from it (`?handler=Delete`) isn't served
  yet. The eShop rewrite posts every form to its page's one `OnPost`.
- ADR 0023 stays as it is: ViewState and event validation remain redacted unless allow-listed, because replay loads
  each target's own fields, which is the assumption 0023 made.
- The proof is a recorded eShop Web Forms session replayed against legacy and the hand-migrated rewrite in
  `quelvo-corpus`, as the MVC app already is.
