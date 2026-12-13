# 0160: Views: @helper becomes a local function, and @name members in code blocks are rewritten

Date: 2026-12-10

## Context

Bonobo Git Server's eval showed 59 compile errors (CS0501, CS1520) in one view, `Views/Repository/Create.cshtml`,
two RZ1007 errors there and two in `Edit.cshtml`, and one RZ1002 (`@helper`) in `Commit.cshtml`. The codemods don't
change these views. The errors come from where ASP.NET Core's Razor parses differently from MVC 5's.

- **`@name` in a code block.** In `@{ object attribs = new { @id = "AllowAnonymousPush" }; }`, MVC 5 read `@id` as
  C#'s verbatim identifier. ASP.NET Core's Razor reads it as a transition and generates `Write(id)`, which breaks the
  generated method's braces. The rest of the view then lands at class level, which is the 59 errors. For a keyword
  (`@class`) it reports RZ1007 instead. Found by emitting the generated C# (`EmitCompilerGeneratedFiles`).
  A first guess, the semicolons after `@Html.X(...)` in the block, changed nothing. In the corpus, 9 views in 3 apps
  have this pattern (Bonobo 4, SmartStoreNET 4, UC Davis CRP 1).
- **`@helper`.** ASP.NET Core has no `@helper`; the documented replacement is a local function with markup. 114
  views in the corpus use `@helper`: SmartStoreNET 95, NuGet Gallery 12, UC Davis Purchasing 6, Bonobo 1.

The same batch looked at Bonobo's 39 CS0616 errors ("is not an attribute class"). They come from its three
`AuthorizeAttribute` subclasses, which override `OnAuthorization` and call `base.OnAuthorization`. ADR 0125 leaves
that shape for a person, since porting it means reproducing MVC 5's base authorization. That stays as it is.

## Decision

- **A new view codemod, `razor-code-block-verbatim-names`.** In an `@{ }` block that opens on its own line, on C#
  lines (not those starting with `@` or `<`, which are output and markup), an anonymous object's member `@name =`
  after `{` or `,` loses its `@`. A C# keyword keeps it escaped as `@@name`, which Razor generates as `@name`. Both
  were checked by compiling Bonobo's `Create.cshtml` on .NET 10: 0 errors, with the generated C# reading
  `new { id = ... }` and `new { @class = ... }`. Names in `@Html.X(..., new { @class = "c" })` expressions are left,
  since Razor parses those as C#.
- **A new view codemod, `razor-helper-local-function`.** `@helper Name(params) { body }` becomes a local function in
  an `@{ }` block that returns `Microsoft.AspNetCore.Html.IHtmlContent`. The body is unchanged, and
  `return HtmlString.Empty;` goes before its closing brace. The markup is written when the function runs, so call
  sites keep `@Name(args)` in markup and in code alike.
  - A `void` local function would need `@{ Name(args); }` in markup and `Name(args);` in code. Telling those apart
    needs Razor's parse, and a wrong guess in markup prints the call as text, silently.
  - **Checked at run time on .NET 10.0.16** with a probe view. One call was in a code block (`@foreach` body) and one
    inline in markup (`before-3 @Header(item) after-3`). The helper's markup rendered in place, in order.
  - Left: helpers under `App_Code` (global, called from other views as `@File.Name()`), a body with `return`, and
    braces that don't balance outside quoted strings and Razor comments.
- **Bonobo's authorize attributes stay** as ADR 0125 decided.

## Consequences

- **Eval against the ADR 0159 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  `bonobo-git-server` goes from 301 distinct errors to 113, and none of those left is in a view. The largest groups
  now are CS0246 ×51 (24 of them in `Helpers/`, 10 in `Data/`), CS0616 ×39 (the authorize attributes above), and
  CS0234 ×18.
- SmartStoreNET's and NuGet Gallery's helpers will be converted once their builds reach the views. App_Code helpers
  (global) are a separate shape, for later.
