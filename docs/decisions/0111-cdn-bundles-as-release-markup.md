# 0111: CDN bundles render as System.Web's Release markup

Date: 2026-12-07

## Context

The owner chose `synthetic-fenwick-training` as the next entry to make build (owner answer, 2026-12-07). Its 7 eval
errors all come from `BundleConfig`, which `global-asax-program` left for two reasons:
- **A CDN bundle.** `bundles.UseCdn = true;` then
  `var jquery = new ScriptBundle("~/bundles/jquery", "https://ajax.aspnetcdn.com/...")`, with
  `jquery.CdnFallbackExpression = "window.jQuery";` and `bundles.Add(jquery)`.
- **A directive.** `#if !DEBUG BundleTable.EnableOptimizations = true; #endif`.

An unmasked build (both removed by hand) showed 2 more errors behind them: `DependencyResolver.Current` in a controller.

In Release, System.Web.Optimization 1.1.3 rendered a CDN bundle as its CDN tag, then a fallback. The format string is
read from the assembly: `<script>({0})||document.write('<script src="{1}"><\/script>');</script>`. DragonBundles has no
CDN option (filed as cadamsmith/dragon-bundles#139). The owner chose to keep the CDN with that exact markup, over
dropping it or adding CDN support to DragonBundles first (owner answer, 2026-12-07).

## Decision

- **`bundles.UseCdn = true` or `false`** in the bundle method is read. A non-literal value, or `UseCdn` set anywhere
  else, leaves the method with a note, as `EnableOptimizations` does.
- **A script bundle with a CDN path** (a literal absolute URL as the second constructor argument) is registered with
  DragonBundles as usual: that is the fallback.
  - With `UseCdn` on, its `@Scripts.Render` becomes `<script src="cdn"></script>`, then, if the bundle has a
    fallback expression,
    `<script>(expression)||document.write('<script src="@Bundles.Script("~/bundles/x")"><\/script>');</script>`.
  - The view gets `@inject DragonBundles.IBundleUrls Bundles`. An `@` in the URL or the expression is written `@@`.
  - Without `UseCdn`, System.Web ignored the path, so the bundle renders as `<script-bundle>`.
- **A bundle variable** may now have, before `bundles.Add(x)`, at most one identity orderer (ADR 0087) and at most one
  `x.CdnFallbackExpression = "literal"`. Anything else keeps the note.
- **Still left with a note:**
  - a style bundle with a CDN path (the corpus has none);
  - a non-literal or relative CDN path, or `CdnPath` set later;
  - a non-literal fallback;
  - a view that names its own `Bundles`.
- **One directive shape is accepted:** `#if !DEBUG`, then only `BundleTable.EnableOptimizations = true;`, then
  `#endif`. It turns on in Release what Release did anyway, and the codemod translates Release (ADR 0077).
  `#if DEBUG`, an `#else`, or any other directive keeps the note.
- **The CDN markup renders in every environment.** System.Web rendered the local files in Debug.

## Consequences

- `quelvo eval --baseline` against the ADR 0110 baseline: 0 regressions. `synthetic-fenwick-training` is classed
  "same": its 7 bundle errors are gone, and the 2 `DependencyResolver` errors the unmasked build predicted show. The
  corpus total goes from 194 to 189, and the baseline is regenerated. Fenwick assets, permits and visitors still build.
- A scratch .NET 10 app with DragonBundles 0.7.1 rendered the generated layout:
  - `<script src="https://ajax.aspnetcdn.com/..."></script>`;
  - then `<script>(window.jQuery)||document.write('<script src="/bundles/jquery?v=dc04aa9a"><\/script>');</script>`;
  - Razor left the nested tag and `<\/script>` alone, and the fallback URL served the bundle.
- Wide tier: all three pass.
  - In synthetic, `global-asax-program` has 1 more note, alone and chained. Training's bundles now translate, so its
    "left" notes give way to the bundles note its siblings have, and to its `Session_Start` notes, now that Global.asax
    converts.
  - `views-webconfig-to-viewimports` has 1 note fewer.
  - NuGetGallery and eShopModernizing are unchanged.
- The corpus has 1 CDN bundle.
