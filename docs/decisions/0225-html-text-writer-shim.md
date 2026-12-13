# 0225: HtmlTextWriter shim, ported from Microsoft's MIT reference source

Date: 2026-12-13

## Context

`HtmlTextWriter` is System.Web's writer for building HTML. It is not only a Web Forms type: MVC code uses it to write
markup by hand. In the common-shapes apps, SmartStore's grid, menu, pager, tab and window renderers use it, and so do
its writer extensions. So do Umbraco's `HtmlTagWrapper` and macro output, Orchard's template processor and NuGet
Gallery's tree view helper. BlogEngine's Web Forms controls use it as well. ASP.NET Core has no such type.
`TagBuilder` and `IHtmlContent` do the same job, but they write different whitespace and need every caller rewritten.

The owner chose to shim it (#37, 2026-12-13). Three questions needed an answer:

- **Where the code comes from.** System.Web's source is MIT licensed in
  [microsoft/referencesource](https://github.com/microsoft/referencesource). A port keeps System.Web's output (block
  tags on their own indented lines, `<br />`, the attributes it encodes and the ones it doesn't). A rewrite from
  scratch would have to rediscover all of that.
- **How many copies.** Existing shims (ADR 0099, 0211) give each project its own copy. That breaks here: SmartStore.Core
  declares `this HtmlTextWriter` extensions that SmartStore.Web.Framework calls, and two copies are two types (CS1929).
- **Package or file.** A NuGet package would be one copy for every project. Publishing one is the owner's call, and
  apps would then depend on a package Quelvo maintains.

## Decision

- **`html-text-writer-shim`** writes `SystemWebUI.cs` in `{RootNamespace}.SystemWebUI`. It contains
  `HtmlTextWriterTag`, `HtmlTextWriterAttribute` and `HtmlTextWriter`, ported from the reference source's
  `HtmlTextWriter.cs`, with Microsoft's copyright and MIT notice in the file's header.
  - **Left out:** styles (`AddStyleAttribute`, `EnterStyle`, `ExitStyle`), the Web Forms layout helpers and the
    `HttpWriter` fast path. A call to one of them fails to compile, which is better than writing something else.
  - **Kept:** members are virtual where System.Web's were, so subclasses keep their overrides.
  - **`<br>`** is self-closing, as on .NET Framework 4.6 and later.
  - **Tests:** what the writer outputs is pinned by tests against the reference source. These cover block and inline
    tags, unknown tags, self-closing tags, URL attributes, encoding and non-breaking spaces.
- **This is the first third-party code Quelvo writes into an app.** It is allowed when the licence is MIT (or as
  permissive), the notice travels with the code, and the file says where it came from. Any other licence needs the
  owner's decision (Apache-2.0 was allowed in ADR 0230).
- **One copy per chain of projects.**
  - A project that uses the types, and has no direct reference that does, gets the copy.
  - A project with such references uses the copy of the one the others build on, meaning the one none of them
    references. This reads only the references' project files and sources (ADR 0078), so it does not depend on which
    project the pipeline reaches first.
  - **Not seen:** a copy two references down, under a reference that does not use the types. That project gets its
    own copy, and a call that mixes the two fails to compile.
- **Usings.**
  - `using System.Web.UI;` becomes a using of the shim's namespace.
  - When the file still names Web Forms types (`Page`, `Control`, ...), the old using stays and the shim's is added
    beside it.
  - `System.Web.UI.` written before a shimmed type becomes `global::{namespace}.`.
  - Left alone: Razor views, and projects that declare a type of the same name.
- **No package for now.** It can be revisited if the cross-project rule misses in practice.
- **`output-cache-response-cache`** now carries `Order` over to `[ResponseCache]`. Umbraco's back office used it,
  and before this change the attribute was left as it was.

## Consequences

- Eval, 2026-12-13, against the baseline:
  - The `HtmlTextWriter` cause (62 errors in 5 of the 6 common-shapes apps) is gone, as are `HtmlTextWriterAttribute`
    (13), `HtmlTextWriterTag` (12) and four smaller causes that came from the writer.
  - `System.Web.UI` drops from 232 to 215.
  - The bar drops from 208 causes and 7,928 errors to 206 and 7,842.
  - No regressions. No errors from mixing two copies (CS1929, CS1503, CS0436).
  - Left: one app's style calls (`AddStyleAttribute` and `HtmlTextWriterStyle`, 2 errors each).
- BlogEngine's uses sit on `Control` and `Page`, and Orchard's `ViewPage` sits on the Web Forms view engine. Those keep
  failing on those types, not on the writer.
- Replay compares response bodies, so a difference between the shim and System.Web shows up there, as a diff.
