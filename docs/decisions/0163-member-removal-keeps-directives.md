# 0163: Removing or moving a member keeps the #region and other directives before it

Date: 2026-12-10

## Context

BlogEngine.NET's 4 compile errors were all CS1028 ("Unexpected preprocessor directive") in `BlogEngine.Core`'s HTTP
modules, and Quelvo caused them. `http-module-middleware` (ADR 0100) removes a module's `Dispose` and replaces its
`Init`. In Roslyn, the `#endregion`, `#region Implemented Interfaces` and `#region IHttpModule` lines before
`Dispose` belong to its leading trivia, and the removal started at the first of them. That dropped two `#region`
lines but kept the `#endregion`s that closed them. `Init`'s replacement started at its own line, so its doc comment
("Initializes a module and prepares it to handle requests...") was left above the generated `Completed` field.

The owner chose three things in a round of questions: keep directives in place (no tidying of emptied regions),
remove `Init`'s doc comment with it, and audit every codemod that removes or moves members.

## Decision

- **A shared helper, `MemberTrivia`.** `CommentStart` gives where a member's own comments begin: after the last
  directive in its leading trivia. `WithoutDirectives` gives the member's `FullSpan`, starting at that line when a
  directive comes before it. When no directive is there, it is exactly the `FullSpan`, so files without directives
  come out as before.
- **`http-module-middleware`:** `Dispose` is removed from its own comments, and `Init` is replaced from its own
  comments. A region named after `IHttpModule` may now hold the middleware members: a stale name, but balanced.
- **The audit**, over every removal that starts in a member's leading trivia:
  - **`child-action-view-component`** (ADR 0107) deleted the moved action by `FullSpan`, and copied from
    `FullSpan.Start` into the new view component. A `#region` before the action was dropped from the controller and
    copied into the component. Both now use `WithoutDirectives`.
  - **`global-asax-program`'s `MemberSpan`** (moved container methods and `Application_Start`, ADRs 0079, 0080)
    deleted by `FullSpan`. It now uses `WithoutDirectives`.
  - **Left as they are:** the `Application_Error` rewrite, which carries the handler's whole leading trivia into its
    replacement; `authorize-attribute-filter`'s anchor, which inserts before a member and never removes; and the
    `WholeLine` helpers, which start at the node itself.
- **Tests** for the three fixed sites, each checked to fail without its fix. For `global-asax-program`, equal counts
  of `#region` and `#endregion` were not enough: the old code dropped one of each together. The test checks that
  the named regions are still there.

## Consequences

- **Eval against the ADR 0162 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated.
  `blogengine-net`'s 4 CS1028 errors, in three files, are gone. It is still at the build stage, so the eval reports it as "same",
  but its count rises from 4 distinct errors to 307. The directive error stopped the compiler before it reported
  anything else in `BlogEngine.Core`. Now the real errors show: `System.Web.Hosting`, `Caching`, `Security` and
  `Configuration` uses, and Web Forms base pages (`BlogBasePage`).
