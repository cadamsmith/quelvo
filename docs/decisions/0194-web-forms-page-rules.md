# 0194: Replay ignores Web Forms plumbing, generated control names and ids, markup a browser renders the same, and the wording of an ASP.NET error page

Date: 2026-12-12

Builds on [0193](0193-web-forms-postback-replay.md) and [0015](0015-webforms-rewrite-keeps-behaviour-not-mechanics.md).

## Context

The first eShop Web Forms replay (cadamsmith/quelvo-corpus#60) replayed all 10 postbacks with the same status on both
sides and 0 database differences. It still reported **366 meaningful differences**, with 11 of 56 requests matching.
Grouped from that run's `result.json`:

- **Web Forms plumbing.** One server `<form id="ctl01">` around the whole page, the `MsAjaxJs` and `WebFormsJs`
  bundles, inline `__doPostBack`, `WebForm_OnSubmit` and `PageRequestManager` scripts, and buttons with a generated
  name (`ctl00$MainContent$ctl07`) and a `WebForm_DoPostBackWithOptions` click handler. The rewrite has none of these.
- **Control names and ids.** `name="ctl00$MainContent$Name" id="MainContent_Name"` against `name="Name" id="Name"`,
  generated validator ids (`MainContent_ctl01`), and pager links whose `MainContent_` ids the rewrite left out.
- **Markup a browser renders the same.** A stray `</a>` in each of legacy's product rows (113 differences), and
  whitespace around `<title>` text (27).
- **Error pages.** 500s render ASP.NET's error page on legacy and an imitation on the rewrite, with different markup
  and .NET 10's wording of a message ("The input string 'abc' was not in a correct format.").
- **Choices made in the hand migration:** client-side validation, scripts at the end of the page, per-form `<form>`
  tags with an antiforgery token, `href="/"` for `../../`, headers, the CSS bundle, and 404 bodies.

## Decision

Decided by the owner in two rounds of questions on 2026-12-12. Four built-in noise rules, which apply to every app:

- **`webforms-plumbing`**: on a Web Forms page (it has `__VIEWSTATE` or `__doPostBack`), removes the server form's
  start and end tags (the form around `__VIEWSTATE`), the scripts that are Web Forms' own (`/bundles/MsAjaxJs`,
  `/bundles/WebFormsJs`, `WebResource.axd`, `ScriptResource.axd`, and inline scripts with `__doPostBack`, `WebForm_`,
  `Sys.WebForms`, `Sys.Application`, `Page_Validators` or `ValidatorOnSubmit`), and on submit buttons the
  `WebForm_DoPostBackWithOptions` click handler and a generated `…$ctlNN` name. The forms a rewrite adds are not
  touched, so a missing or extra form still shows.
- **`webforms-control-ids`**:
  - on a Web Forms page, a control-tree name is cut to the control id, the same rule replay posts with (ADR 0193);
  - on a Web Forms page, an id with one of the app's naming-container prefixes (`MainContent_`) is removed. That covers
    renamed ids, generated ones and ids the rewrite left out. The prefixes are learned from the recording: an id that
    ends with `_` plus the control id of its element's control-tree name;
  - on any page, an id equal to its element's name is removed, so the rewrite's `name="Name" id="Name"` pairs with
    legacy's input;
  - **except** when the app's own scripts or styles in the recording refer to the id (`#MainContent_Name`, or the id
    in quotes). A JavaScript or CSS response counts, and so does an inline script or style, as long as it isn't Web
    Forms' own plumbing. That rename stays a difference, because a script that looked the element up would break.
- **`browser-html`**: drops an end tag with no open element of its name, as the HTML parser does, and collapses the
  whitespace in `<title>`. The contents of scripts, styles, text areas and comments are left alone.
- **`aspnet-error-page`**: a page with "Server Error in '" and "Exception Details:" becomes
  `<ASP.NET error page: <exception type>>`. Two error pages match when the status and the exception type are the
  same, whatever the markup or the message's wording.

Not built in:

- **Relative links** (`../../` against `/`). The owner didn't want a built-in rule: a link that only works at the site
  root would be missed under a virtual directory.
- **The hand migration's own choices** are accepted in eShop's `replay-accept.json` in quelvo-corpus, each with a
  reason. These are client-side validation and its scripts, the rewrite's forms and antiforgery token, the relative
  links, the headers (with the MVC replay's reasons), the CSS bundle, the 404 bodies, and the tampered drop-down value
  refused by the foreign key (ADR 0015).

## Consequences

- Re-scoring that run's responses with these rules and the accept list leaves 0 open differences. Every accept rule
  matches at least one.
- `aspnet-error-page` changes the text an accept rule sees. The eShop MVC replay's rule for its 500 without a token
  matched the page's message, so the MVC accept list gains a rule for `System.Web.Mvc.HttpAntiForgeryException`. Its
  old rule stays for the job still pinned to an older quelvo. Another app's accept rules that match error-page text
  need the same check when its pin moves.
- The id-equals-name rule applies to MVC pages too. It can only hide a difference where one side had `id` equal to
  `name` and the other had no `id`.
- An id generated without a known prefix (a page with no named controls in the recording) is not removed. It shows as
  a difference until the recording has a page that teaches its prefix.
- `browser-html` keeps a simple stack of open elements, not the full HTML tree-building rules. An implied end tag
  (`<li>` closed by `</ul>`) is handled, but a stray `</p>`, which a browser turns into an empty paragraph, is dropped.
