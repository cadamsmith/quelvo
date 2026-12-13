# Web Forms to Razor Pages

## Detect

- `.aspx` pages with code-behind (`.aspx.cs`, `.aspx.designer.cs`), `.master` pages, `.ascx` user controls.
- `System.Web.UI` in code; `asp:` server controls; `<form runat="server">`; `ScriptManager`.
- `MapPageRoute` in `RouteConfig`; `GetRouteUrl` in pages.
- `quelvo scan`: QV3003 (pages), QV3004 (user controls), QV3005 (master pages), QV2012 (server controls by kind),
  QV2013 (`ViewState[...]`), QV2014 (`UpdatePanel`), QV2015 (data-source controls) (ADR 0136).
- Not this recipe: `.aspx` files with no code-behind used as MVC views (the Web Forms view engine). Those are MVC
  views to rewrite in Razor, not pages.

## Steps

1. Read [ADR 0012](../docs/decisions/0012-webforms-to-razor-pages.md) and
   [ADR 0015](../docs/decisions/0015-webforms-rewrite-keeps-behaviour-not-mechanics.md): behaviour is kept, Web Forms
   mechanics are replaced by their Razor Pages counterpart failing the same way, security holes are not reproduced.
2. Convert the project, packages and `Global.asax` first ([sdk-style-conversion](sdk-style-conversion.md),
   [global-asax-to-program](global-asax-to-program.md)). Drop FriendlyUrls, the ScriptManager packages and
   `Microsoft.AspNet.Web.Optimization.WebForms`.
3. One page at a time: `X.aspx` + `X.aspx.cs` → `Pages/X.cshtml` + `Pages/X.cshtml.cs`. Keep the code-behind's class
   name and namespace on the page model, so logger names and log lines stay the same. Delete the `.designer.cs`.
4. Map the page lifecycle: `Page_Load` → `OnGet`. If `Page_Load` also ran on postback, `OnPost` does that work too;
   a `!IsPostBack` branch is `OnGet` only. Each button's click handler → `OnPost` (named handlers when one form has
   several buttons).
5. Map the controls: master page → layout, `ContentPlaceHolder` → `RenderBody()`/sections; user control → partial or
   view component; `ListView`/`Repeater`/`GridView` templates → `foreach` (with the empty template as an `if`);
   `HyperLink` + `GetRouteUrl` → `<a href>`; `Label` → `<span>`; `TextBox` → `<input>`; `DropDownList` → `<select>`
   with the selected value marked; `Image` → `<img>`; `asp:Button` → `<input type="submit">`.
6. Name each form field after the legacy control's id (`Name`, not `ctl00$MainContent$Name`). Replay matches a
   recorded postback to the rewritten form by id.
7. Routes: each `MapPageRoute` becomes the page's `@page` template or an `AddPageRoute`. Legacy also served every
   page at its physical path (`/Catalog/Edit.aspx`): add those routes too. A page with no route answered only at its
   `.aspx` path: give it `@page "/About.aspx"`, which removes Razor's default `/About`.
8. Read posted values as legacy did: `Request.Form` and the same `int.Parse`/`decimal.Parse`/`Convert.ToInt32`
   calls, not model binding (see Gotchas).
9. Replace ViewState and event validation with the anti-forgery token, failing with the same status
   ([antiforgery-failure-status](antiforgery-failure-status.md)).
10. Keep the error page legacy showed (see Gotchas on `customErrors`).

## Gotchas

- **A Dynamic Data folder is not a set of pages to rewrite.** Templates under `PageTemplates/` and `FieldTemplates/` are
  ASP.NET Dynamic Data, which is not migrated: `dynamic-data-not-migrated` keeps the folder out of the build and
  comments out its registration, and the scan reports it as QV3008 ([ADR 0224](../docs/decisions/0224-dynamic-data-not-migrated.md)).
- **Validators may never have run on the server.** Click handlers that check `ModelState.IsValid` (always true when
  the page does no model binding) instead of `Page.IsValid` relied on the browser alone: an empty required field is
  saved and a bad number is a 500 from `Parse`. Model binding would turn those into model-state errors, and nullable
  reference types would make strings required. Keep client-side validation (jQuery Validation with `data-val-*` and
  the same messages) and keep the server unchecked, unless the owner decides otherwise.
- **ViewState carried values across the postback.** A `ReadOnly` `TextBox` ignores what is posted for it, so its
  value came back from ViewState; a control missing from a post kept its rendered value. Without ViewState, load the
  stored record on post and take those values from it, or the client can now change a read-only field.
- **Saving a second instance of a loaded EF6 entity** fails ("an entity with the same key is already attached"). If
  the post handler loads the record (previous gotcha), update that instance with exactly the fields legacy set.
- **Route values without a type constraint.** Legacy parsed `{id}` with `Convert.ToInt32`, so `abc` was a 500 and a
  missing id on the `.aspx` path was id 0. An `{id:int}` constraint turns the first into a 404.
- **Razor Pages validates an anti-forgery token on every POST** and answers 400. Legacy forms had no token: a tampered
  ViewState or event-validation field was a 500, and a POST without `__VIEWSTATE` was not a postback at all (it
  rendered the page). Switch Razor's check off (`IgnoreAntiforgeryTokenAttribute` as a page convention) and add a
  filter that validates unsafe methods only and lets `AntiforgeryValidationException` through.
- **Event validation refused drop-down values the page never rendered.** Without it, such a value reaches the code;
  in eShop the database's foreign key refused it with a 500 instead. Check what refuses it in each app.
- **`customErrors` missing means `RemoteOnly`**: local requests got the detailed error page, titled with the innermost
  exception's message (Web Forms wraps page exceptions in `HttpUnhandledException`). Tests and recordings made
  locally may read that title. ASP.NET Core in Production writes an empty 500 without an exception handler.
- **`asp:Label` and `Literal` do not HTML-encode.** Razor does. Keep the encoding (ADR 0015) and list the difference.
- **Pages wrapped everything in one `<form runat="server">`**; a rewritten layout should not, or every page posts
  anywhere. Only pages that post get a form.
- **ScriptManager emitted scripts** (`WebResource.axd`, `ScriptResource.axd`, the `WebFormsJs` and `MsAjaxJs` bundles,
  `ScriptResourceMapping` names such as `jquery` and `respond`). The rewrite keeps only what the pages still use; see
  [bundling-replacement](bundling-replacement.md).
- **FriendlyUrls packages do not mean FriendlyUrls is on.** Without `EnableFriendlyUrls()` the mobile master and
  `ViewSwitcher` are dead code, and extensionless URLs for unrouted pages are 404s.
- Session state was on for pages and off for static files: run `Session_Start`'s replacement only for page endpoints.
- Not met yet: `UpdatePanel` partial postbacks, data-source controls (`SqlDataSource`, `ObjectDataSource`), `GridView`
  paging and sorting by postback, third-party control suites. Each needs its own entry when an app has it.

## Verify

- Run the legacy smoke checks against the rewrite. Checks of Web Forms mechanics (ViewState fields, `ctl00$` names,
  tampered postbacks) are replaced by checks of their counterparts, each with a comment and a log entry (ADR 0015).
- Replay: map recorded postbacks to the rewritten forms by control id, harvest a fresh anti-forgery token per form,
  and ignore `__VIEWSTATE`, `__EVENTVALIDATION` and `__EVENTTARGET`. Compare status codes and data; page HTML will
  differ.
- Compare static files byte for byte with legacy's (they are copied unchanged).
- Client-side validation needs a browser; replay does not run scripts.
