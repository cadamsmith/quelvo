# 0045: `Html.Partial` and `RenderPartial` become `await PartialAsync` and `RenderPartialAsync`, only where `await` binds to the call alone

Date: 2026-11-28

## Context

Codemod rank 9 in #26 (eShop MVC log entry 11). ASP.NET Core keeps `Html.Partial` and `Html.RenderPartial`, but
analyzer `MVC1000` flags them as a deadlock risk: a warning, and an error under warnings as errors. The hand migration
rewrote eShop's one call to `@await Html.PartialAsync("CatalogTable", Model.Data)`. The async overloads take the same
arguments as MVC 5's sync ones (name; name and model; name and `ViewDataDictionary`; all three).

In the legacy views of the wide-tier corpus every call has one of two shapes: `@Html.Partial(...)` as a whole implicit
expression (some with arguments over several lines, some inside an `@<text>` template), and
`@{ Html.RenderPartial(...); }`. No `.cs` file calls either.

Razor compiles a view's body and its templated delegates (`@<text>...</text>`) to async code, so `await` works there.
A method in `@functions`, an `@helper` or a local function is not async: `await` inside one fails with CS4033 (checked
on a scratch .NET 10 MVC app).

## Decision

`html-partial-async` is a single-file codemod (`ICodemod`) for `.cshtml` files. It works on text and parses each
argument list with Roslyn, like `actionlink-named-arguments`.

- `@Html.Partial(args)` becomes `@await Html.PartialAsync(args)`, when the `@` is a transition (not `@@` and not an
  e-mail address such as `x@Html`) and the call is not followed by `.Name`, `[`, `?.` or `?[`, where `await` would
  apply to the whole chain.
- `Html.RenderPartial(args);` becomes `await Html.RenderPartialAsync(args);`, when it is a whole statement: the
  previous non-whitespace character is `{`, `;` or `}`, and a `;` follows the call.
- Left alone, for `MVC1000` to keep reporting: `@(Html.Partial(...))`, a call inside a larger expression, a brace-less
  `if (x) Html.RenderPartial(...);`, any call inside `@functions` or `@helper` blocks, argument lists Roslyn cannot
  parse cleanly (such as a Razor template argument), receivers other than `Html`, and `.cs` files, where going async
  changes a method's signature.
- `PartialAsync`, not the `<partial>` tag helper: it is what the hand migration used, and it is an in-place rewrite
  that keeps the arguments as they are.

## Consequences

- On the wide tier it rewrites all 96 calls in the legacy views, in 48 files: NuGet Gallery 40 files (80 calls),
  eShop MVC 2 (its `src` app and `eShopPorted`, 1 call each), and 6 in the template family (14 calls). None is left
  behind. The 12 apps pass alone and chained. On eShop MVC the rewritten line equals the hand fix.
- A local function in `@{ }` that calls `Html.RenderPartial` is not detected: the rewrite fails to compile with
  CS4033, which is loud. None is in the corpus.
- An `@helper` block is left as it is. ASP.NET Core does not support `@helper`; whoever rewrites it to a templated
  delegate or a partial can then use the async calls.
- Arguments are not touched. A `new ViewDataDictionary { ... }` argument fails to compile on ASP.NET Core, which has
  no parameterless constructor; that is a separate, loud fix.
