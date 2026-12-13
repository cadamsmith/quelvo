# HTML helper calls that bind to a different overload

## Detect

- `Html.ActionLink("text", "action", null, new { ... })`: a positional `null` third argument with an anonymous
  object fourth.
- More generally, any HTML helper call with a positional `null` where ASP.NET Core added a `string` overload
  (`controllerName`) at that position.
- `Html.Partial(...)` and `Html.RenderPartial(...)` (analyzer `MVC1000`).
- `Html.ActionLink("text", "action", "Controller", new { ... })`: four positional arguments with a string third.
- `Html.EditorFor`, `Html.TextBoxFor` or `Html.HiddenFor` on an integer property (`int`, `long`, `short`, `byte`, and
  their nullable forms) in a form with client-side validation (`jquery.validate.unobtrusive`).
- `quelvo scan` flags the first as QV2010 (the `actionlink-named-arguments` codemod fixes it) and the string-third
  call as QV2011 (not rewritten: see Gotchas). The `html-partial-async` codemod rewrites `@Html.Partial(...)` and
  `Html.RenderPartial(...);` statements in views (ADR 0045); `MVC1000` reports the calls it leaves.

## Steps

1. Name the arguments: `Html.ActionLink("text", "action", routeValues: null, htmlAttributes: new { ... })`.
2. Replace `Html.Partial` with `await Html.PartialAsync` and `Html.RenderPartial` with `await Html.RenderPartialAsync`
   (or `<partial>`). The `html-partial-async` codemod does the plain cases; rewrite the rest (`@(Html.Partial(...))`,
   calls inside a larger expression or a `.cs` helper) by hand.
3. Helpers that return `IHtmlString` (`MvcHtmlString`, `HtmlString`) return `IHtmlContent` on ASP.NET Core: Razor
   writes either without encoding. In a class library, the `ihtmlstring-to-ihtmlcontent` codemod renames the type and
   imports `Microsoft.AspNetCore.Html`, whose `HtmlString` keeps its `string` constructor
   ([ADR 0098](../docs/decisions/0098-ihtmlstring-to-ihtmlcontent-in-libraries.md)). In files that import
   `System.Web.Mvc`, `mvc-html-helpers` moves extension receivers from `HtmlHelper` to `IHtmlHelper`, and
   `MvcHtmlString` (`Create`, `Empty`, the type) to `HtmlString`
   ([ADR 0161](../docs/decisions/0161-directory-services-packages-and-mvc-html-helpers.md)). A class of the app's own
   that implemented `IHtmlString` with `ToHtmlString()` gets a `WriteTo` that writes that string raw
   (`ihtmlstring-writeto`, [ADR 0162](../docs/decisions/0162-ihtmlstring-writeto-and-routevaluedictionary.md)).
   Replace other `ToHtmlString()` calls with `HtmlString.Value` or by writing the content to a `TextWriter`.
   The routing types ASP.NET Core has by the same name (`RouteValueDictionary`, `RouteData`, `RouteCollection`, ...)
   move to `Microsoft.AspNetCore.Routing` (`route-value-dictionary`, same ADR, widened by
   [ADR 0203](../docs/decisions/0203-routing-types-http-abstractions-and-url-helper.md)), and `UrlHelper` as a type
   becomes `IUrlHelper` (`url-helper-interface`, ADR 0203).
4. Views: `razor-helper-local-function` turns `@helper Name(...) { }` into a local function returning `IHtmlContent`,
   so `@Name(args)` call sites stay as they are; helpers under `App_Code` are left. `razor-code-block-verbatim-names`
   fixes `new { @name = ... }` inside `@{ }` blocks, keeping `@@class` for keywords
   ([ADR 0160](../docs/decisions/0160-razor-helpers-and-code-block-verbatim-names.md)).
5. `allow-html-drop` removes `[AllowHtml]`
   ([ADR 0159](../docs/decisions/0159-shared-failures-caching-allowhtml-web-configuration.md)): see Gotchas.
6. For integer properties with client-side validation, register an `IClientModelValidatorProvider` that adds
   `data-val-number` for the integer types (`AddViewOptions(o => o.ClientModelValidatorProviders.Add(...))`), using
   `ModelBindingMessageProvider.ValueMustBeANumberAccessor` for the message, which is MVC 5's text.

## Gotchas

- MVC 5 bound the `null` to `routeValues` and the object to `htmlAttributes`. ASP.NET Core also has
  `ActionLink(linkText, actionName, string controllerName, object routeValues)`, and `null` converts better to
  `string`, so the attributes become route values: `<a href="/?class=btn%20esh-button">` with no `class`. No error
  and no warning. Five links in eShop MVC, including the home page's main button.
- The string-third call is different. MVC 5 has no four-argument overload with a controller name, so it used the
  string as route values (the link gets `?Length=4`, the string's only property) and the object as HTML attributes.
  ASP.NET Core binds the string to `controllerName` and the object to route values, so both the URL and the
  attributes change. The author almost always meant a controller, but fixing that changes a URL the legacy app
  served. The owner chooses: `ActionLink("text", "action", "Controller", routeValues: null, htmlAttributes: new { ... })`
  for the intended link (replay will show the URL change), or named `routeValues:`/`htmlAttributes:` arguments to keep
  the legacy URL. Rare in practice (#32).
- MVC 5 wrote `data-val-number="The field X must be a number."` on every numeric input. ASP.NET Core writes it only
  for `float`, `double` and `decimal`. Integer inputs lose the client-side number check: no error and no warning, and
  the server still rejects the value after the post. In eShop MVC that was Stock, Restock, Max stock and the hidden
  `Id` on Create and Edit (quelvo-corpus MIGRATION-LOG entry 27). The inputs render `type="number"` in both, so a
  browser filters most input anyway.
- MVC 5 and ASP.NET Core encode attribute values and text differently (`&#39;` against `&#x27;`, `+` against
  `&#x2B;` in a `data-val-regex-pattern`). The browser decodes both to the same value; replay ignores it (ADR 0037).
- An HTML helper extension left on the concrete `HtmlHelper` compiles and is never found: views call helpers on
  `IHtmlHelper`.
- MVC 5 rejected posted values that looked like HTML unless the property had `[AllowHtml]` (or the action
  `[ValidateInput(false)]`, which `allow-html-drop` also removes, ADR 0180). ASP.NET Core has no
  request validation, so every property now accepts HTML. Encoded output, Razor's default, is what protects the
  pages: look for `Html.Raw` over user input. Say so in the report.
- `IHtmlString` meant the string was already HTML. The generated `WriteTo` writes it raw; encoding it would
  double-encode every class that returns markup.
- `MvcHtmlString.ToHtmlString()` and other uses of `HtmlHelper` are left to fail to compile.
- `MVC1000` is a warning; it only fails the build with warnings as errors.
- `await` fails with CS4033 inside a method in `@functions` or a local function; only the view body and `@<text>`
  templates are async. Move the call out, or make the method async and await it.
- A `new ViewDataDictionary { ... }` argument to a partial call does not compile on ASP.NET Core (no parameterless
  constructor). Use `new ViewDataDictionary(ViewData) { ... }`.
- C# directly in a tag's attribute list (`<option @(x ? "selected" : "")>`) is RZ1031 on any element a tag helper
  targets (`option`, `form`, `a`, ...). Write the attribute with a `bool` value instead, `selected="@(x)"`: Razor
  renders `selected="selected"` when true and leaves it out when false. The `conditional-boolean-attribute` codemod
  does this for the boolean attributes ([ADR 0103](../docs/decisions/0103-conditional-boolean-attributes.md)).

## Verify

- Replay compares rendered HTML: look for `?class=` or other attribute names in generated `href` values.
- Build with warnings as errors to catch `MVC1000`.
- Replay an Edit or Create form: integer inputs carry `data-val-number` on both sides.
