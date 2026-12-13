# 0089: The template family gets stand-in library files; the eval manifest moves to that corpus commit

Date: 2026-12-07

## Context

ADR 0087 found why three template-family apps kept their `BundleConfig`. The starter's bundles name
`jquery-{version}.js`, `jquery.validate*`, `modernizr-*`, `bootstrap.js` and `bootstrap.css`, which a real MVC 5 app
gets from the jQuery, jQuery.Validation, Microsoft.jQuery.Unobtrusive.Validation, Modernizr and bootstrap NuGet
packages. The stamped apps had none of those files, so `global-asax-program` could only refuse their bundles.

That was a gap between the synthetic apps and the apps they model, not a gap in the codemod. Nothing in quelvo-corpus
records or replays these apps; `build-legacy.yml` only builds them. The owner chose to add stand-in files rather than
leave the corpus as it was.

## Decision

- **quelvo-corpus #43**: the template-family stamp writes stand-ins in the apps that bundle (visitors, training,
  assets).
  - The real file names, at the versions of each app's era: jQuery 1.10.2, 3.3.1 and 3.4.1; Modernizr 2.6.2 and 2.8.3.
  - The `.min`, `.intellisense`, `-vsdoc` and `.min.map` companions, so System.Web's ignore and `.min` rules meet what
    they met in a real app.
  - Each file's content is an invented one-line comment, so no library code is committed.
  - The files are listed as `<Content Include>`.
  - Permits renders plain tags instead of bundles and is unchanged.
- **The manifest moves to quelvo-corpus commit `8b061cff60bd97059625e7352f9b62c827072df4`** (the merge of #43), and the
  baseline is regenerated at it.

## Consequences

- `quelvo eval --baseline` against the ADR 0088 baseline: 0 regressions, 2 better, 0 new errors. Across all ten entries
  the total goes from 218 errors to 212.
  - `synthetic-fenwick-assets` goes from 4 errors to 1.
  - `synthetic-fenwick-visitors` goes from 4 to 1.
  - Their bundles translate to DragonBundles, which removes the `BundleConfig.cs` errors and the
    `System.Web.Optimization` using in `Global.asax.cs`.
- `synthetic-fenwick-training` is unchanged: `UseCdn`, its CDN bundle with a fallback, and `#if` still refuse.
- Assets, visitors and permits now each fail on one error, `HttpApplication` in `Global.asax.cs`. The starter's
  `Session_Start` reads `User`, an `HttpApplication` member, so the request events cannot become middleware
  (ADR 0080).
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. synthetic changes because its files changed:
  - Files: 601 to 643, the 42 stand-ins.
  - `global-asax-program` notes: 35 to 37 with each codemod alone, and 29 to 31 chained. With the codemod alone, each of the two apps loses
    "RegisterBundles is left" and "static files are not served" and gains the DragonBundles reference, NUglify and
    `SourceRoot` notes.
  - `gone-namespace-usings` applicable, chained: 7 to 3. Each app's `BundleConfig.cs` is deleted, and its
    `Global.asax.cs` loses the `System.Web.Optimization` using, before the codemod runs.
- The eval now measures bundles against files shaped like the real packages' files. A real app's library files hold
  real code: the codemod reads only their names, so the stand-ins measure the same thing.
