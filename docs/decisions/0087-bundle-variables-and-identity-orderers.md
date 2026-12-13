# 0087: Bundles built in a variable, and orderers that keep the listed order

Date: 2026-12-07

## Context

After ADR 0086, `System.Web.Optimization` and `BundleCollection` were each in 4 of 10 eval entries. Running
`quelvo migrate` on each entry shows why `global-asax-program` left their `BundleConfig`:

- **`synthetic-static-context`** builds one bundle in a variable, sets `app.Orderer = new AsListedOrderer()`, then
  calls `bundles.Add(app)`. `AsListedOrderer` is a nested `IBundleOrderer` whose `OrderFiles` returns `files`. ADR 0077
  left both shapes: bundles built in variables, and custom orderers.
- **`synthetic-fenwick-assets`, `-visitors` and `-training`** keep the MVC 5 template's bundles: `jquery-{version}.js`,
  `jquery.validate*`, `modernizr-*`, `bootstrap.js` and `bootstrap.css`. The apps do not contain those files: no
  `Scripts` folder and no jQuery or Bootstrap package. The codemod correctly refuses a bundle whose files it cannot see.
  That is a gap in the corpus, not in the codemod, and it is left to the owner (see Consequences). Training also uses
  `UseCdn`, a CDN path with `CdnFallbackExpression` and an `#if`.

## Decision

- **A bundle built in a variable translates** when the rest of the method uses the variable only in
  `x.Orderer = new T();` (optional) and then one `bundles.Add(x);`, in that order. Any other use refuses the method,
  as before: `Transforms`, `CdnFallbackExpression`, a second `Add`, or an `Include` on the variable.
- **An orderer translates only when it is an identity orderer:**
  - It is the project's only class named `T`, and it implements `IBundleOrderer`.
  - `OrderFiles` is its only member, and it returns its files parameter as it is (`return files;` or `=> files`).
  - Nothing outside the `BundleCollection` method uses it.

  The bundle is then served as listed: the ignore list and `.min` replacement still apply, and only
  `DefaultBundleOrderer`'s re-sort is skipped.
- **As listed, a wildcard or `{version}` that matches more than one file refuses.** Those files came in the folder
  listing's order, which nothing pins once the orderer stops sorting them.
- **The orderer goes with the method.** A nested orderer does not count against the "the class is all the file holds"
  rule, so `BundleConfig.cs` is deleted. An orderer in a file of its own is deleted with that file when it is all the
  file holds; otherwise it is kept with a note.

## Consequences

- `quelvo eval --baseline` against the ADR 0086 baseline: 0 regressions, 1 better, 0 new errors.
  - `synthetic-static-context` goes from 39 errors to 33. It loses the five `BundleConfig.cs` errors and the
    `System.Web.Optimization` using in `Global.asax.cs`, as predicted.
  - Across all ten entries the total goes from 234 to 228.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. Two counts change in synthetic, both from
  static-context:
  - `global-asax-program` notes, each codemod alone: 34 to 35. Two notes go: "RegisterBundles is left" and "static
    files are not served". Three come: the DragonBundles package reference, NUglify minification and `SourceRoot`.
  - `gone-namespace-usings` applicable, chained: 8 to 7, because `BundleConfig.cs` is now deleted before it runs.
- The three Fenwick template apps still fail on bundles until their library files exist. The two options, both the
  owner's call: add stand-in files to quelvo-corpus, or keep the corpus as it is and accept the refusal.
- Training's CDN bundle, `UseCdn` and `#if` remain untranslated whatever the corpus does.
