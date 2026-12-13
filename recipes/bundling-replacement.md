# Replace System.Web.Optimization bundling

## Detect

- Package `Microsoft.AspNet.Web.Optimization` (`quelvo scan` finding `QV1003`).
- `App_Start/BundleConfig.cs`; `@Scripts.Render(...)` and `@Styles.Render(...)` in Razor views.

## Steps

The `global-asax-program` codemod does steps 1 to 3 when it can be sure of every bundle
([ADR 0077](../docs/decisions/0077-bundles-to-dragonbundles.md)). It registers each bundle with
[DragonBundles](https://github.com/cadamsmith/dragon-bundles) at the same URL, as the explicit list of files System.Web
served in Release, in System.Web's order. It also rewrites `@Scripts.Render`/`@Styles.Render` to `<script-bundle>`/
`<style-bundle>`, with no `integrity` or `data-bundle` attributes so the markup stays as it was, and `@Scripts.Url` to
`IBundleUrls`. The `static-files-wwwroot` codemod runs first and moves the files under `wwwroot`
([ADR 0081](../docs/decisions/0081-static-files-to-wwwroot-and-gone-namespace-usings.md)); if some are still at the
project root, it sets `SourceRoot = "."`. `package-map` swaps the
package. DragonBundles is maintained by Quelvo's author. If it is not wanted, plain tags with the same file lists
are the fallback.

1. List every bundle and the files System.Web actually served in it, in order (see Gotchas).
2. Choose the replacement: a runtime bundler that keeps the bundle URLs (DragonBundles, or
   `LigerShark.WebOptimizer.Core`), plain `<script>`/`<link>` tags (simplest), or a build-time bundler. Keep the URLs
   when recorded traffic or other sites request them.
3. Replace each `@Scripts.Render`/`@Styles.Render` call with the new tags. A path that is not a bundle rendered a plain
   tag for that file.
4. Move `Scripts/` and `Content/` under `wwwroot` with the same folder names (the static-files-wwwroot recipe), then
   remove DragonBundles' `SourceRoot`. Until then, `SourceRoot = "."` reads them from the project folder, and
   `dotnet publish` needs a `<Content Include>` for those folders. Moving only some of them breaks startup:
   DragonBundles reads from one root.
5. Delete `BundleConfig` and the package.

## Gotchas

- DragonBundles publishes a source map by default, and with it the original scripts. System.Web.Optimization never
  did. `global-asax-program` turns it off (`EmitSourceMaps = false`, DragonBundles 0.8.0,
  [ADR 0189](../docs/decisions/0189-dragonbundles-0.8-no-source-maps.md)). The minified code then matches the legacy
  bundle's except for a line break between files. Replay calls that harmless: both scripts minify to the same code.
- Script order inside a bundle was defined by `BundleConfig` plus built-in ordering rules: `reset.css`,
  `normalize.css`, jQuery (then jQuery UI, unobtrusive, validate), Modernizr, Dojo, MooTools, Prototype and Ext go
  first. Get it wrong and pages break at runtime only.
- A CDN bundle (`new ScriptBundle(path, cdnPath)` with `bundles.UseCdn = true`) rendered the CDN tag in Release, then
  `<script>(fallbackExpression)||document.write('<script src="bundle URL"><\/script>');</script>`. DragonBundles has no
  CDN option ([dragon-bundles#139](https://github.com/cadamsmith/dragon-bundles/issues/139)), so the codemod writes
  that markup into the view, with the local bundle's URL from `@Bundles.Script(...)`
  ([ADR 0111](../docs/decisions/0111-cdn-bundles-as-release-markup.md)). It renders in every environment; System.Web
  rendered the local files in Debug.
- A bundle's own `Orderer` replaced those rules. One whose `OrderFiles` returns `files` as it is serves the files as
  listed. The codemod translates that shape (a bundle in a variable, then `x.Orderer = new T()`, then `bundles.Add(x)`)
  and deletes the orderer with `BundleConfig` ([ADR 0087](../docs/decisions/0087-bundle-variables-and-identity-orderers.md)).
  Any other orderer decides the order in code: read it.
- In Release, a listed `x.js` with an `x.min.js` beside it was served from `x.min.js`. A wildcard also picked up the
  `.min` files, and `-vsdoc`, `.intellisense`, `.debug` and `.map` files were never served. eShop MVC's CSS bundle was
  served from `bootstrap.min.css`, although `BundleConfig` lists `bootstrap.css`.
- Wildcards and `{version}` tokens in bundle definitions hide which files were actually served. List them
  explicitly: in eShop MVC, `~/Scripts/modernizr-*` matched two versions of Modernizr, and both were served.
  A folder's files (a `*` pattern or `IncludeDirectory`) came in ordinal, case-insensitive name order, before the
  default orderer moved its file sets (`jquery*`, `modernizr-*`, ...) first; `FileSetOrderList.Clear()` kept the
  listing order. An `Include` of a missing file was skipped silently (DragonBundles ADR 0018). The codemod writes
  those orders and drops the missing files, with a note; a bundle left with no files that nothing names is not
  registered ([ADR 0179](../docs/decisions/0179-bundles-on-system-webs-measured-folder-order.md)).
- Web Forms adds a second source of script tags: the `ScriptManager`, with `ScriptResourceMapping` names (`jquery`,
  `bootstrap`, `respond`, rendered as the `.min.js` files outside debug), `WebResource.axd`/`ScriptResource.axd`, and
  the `WebFormsJs` and `MsAjaxJs` bundles. A rewritten page that no longer posts back needs none of the Web Forms
  runtime; keep only the scripts the pages use.
- `Bundle.config` can declare the same bundle path as `BundleConfig` with other files. Check which one legacy served:
  in eShop Web Forms, legacy's unminified CSS bundle showed `BundleConfig`'s four files, not `Bundle.config`'s two.
- Bundles behaved differently in debug (separate files) and release (minified, one file).
- CSS bundling rewrote relative `url(...)` paths only for files included with `CssRewriteUrlTransform`. Any other
  file was served as written, so its `url()`s resolved against the bundle's folder. DragonBundles rebases by default;
  `RebaseUrls = false` or `KeepUrlsIn` keeps legacy's behaviour per bundle or file.
- `Scripts.Url` became `IBundleUrls`. It throws for a name that is not registered, and in Development it returns the
  bundle URL, not one per file.
- A bundle item's own `IItemTransform` (Bonobo's `CssRewriteUrlTransformWrapper`, around `CssRewriteUrlTransform`)
  rewrote each file before bundling, most often fixing relative `url(...)` paths in CSS. Check that DragonBundles
  rewrites CSS URLs the same way. If it doesn't, keep the files where the bundle's URL resolves the same relative
  paths, or file the gap on cadamsmith/dragon-bundles; don't port the transform by hand.

## Verify

- Replay compares the HTML: the script and style references must resolve (no 404s for assets).
- Record requests for the bundle URLs themselves, or mark them as intentionally replaced.
- Open the key pages in a browser and check the console; replay does not execute JavaScript.
