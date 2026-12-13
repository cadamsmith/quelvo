# 0077: BundleConfig becomes DragonBundles registrations at the same URLs, with the files System.Web served

Date: 2026-12-06

## Context

After the Global.asax codemod (ADR 0076), `BundleConfig` was the next mechanical leftover in eShop's MVC app (2 of its
9 build errors). Every MVC 5 template app has a `BundleConfig` and `@Scripts.Render`/`@Styles.Render` in its views. The
`bundling-replacement` recipe offered three replacements: plain tags, a build-time bundler, or a runtime bundler that
keeps the bundle URLs. `package-map` mapped the package to `LigerShark.WebOptimizer.Core`, which the eShop hand
migration used (MIGRATION-LOG entry 9).

Keeping the URLs matters to Quelvo: recorded traffic, cached HTML and other sites request `/bundles/...`, and replay
compares those responses. A codemod also has to say exactly which files a bundle served. `BundleConfig` does not say
that: System.Web.Optimization reordered files, swapped in `.min` files in Release, and expanded wildcards and
`{version}` tokens against the disk.

The owner chose [DragonBundles](https://github.com/cadamsmith/dragon-bundles) (MIT, net8/net10/net48), the
owner's own library. It serves a bundle at the path `BundleConfig` gave it on both frameworks, with the same
registration API. Problems found in it are filed as issues there, not worked around here. This ADR targets 0.7.1. 0.7.0
added what this codemod first had to leave as notes on 0.6.0: `SourceRoot`, keeping CSS `url()`s as written, and
`IBundleUrls`. 0.7.1 fixed two problems found while adopting it (below).

## Decision

- **`global-asax-program` translates a fourth kind of `App_Start` method**: a static method taking a
  `BundleCollection`. Same all-or-nothing rule as ADR 0076: the method is deleted and its call removed only when every
  statement translates. Otherwise it stays with a note naming the lines and why.
- **What translates:** `bundles.Add(new ScriptBundle("~/x").Include(...))` and `StyleBundle`, with chained
  `Include`s of string literals, `Include(path, new CssRewriteUrlTransform())` (DragonBundles' default: `url()`s
  rebased to the file's folder), and `BundleTable.EnableOptimizations = true`.
- **Left:**
  - a plain `Bundle`, CDN paths and `UseCdn`, `IncludeDirectory`, custom orderers or transforms, bundles built in
    variables, and non-literal arguments;
  - a file that is not in the project, a pattern that matches nothing, and a pattern System.Web does not take;
  - `EnableOptimizations` set to anything but `true`, in the method or anywhere else in the project;
  - preprocessor directives in the method (parsed with no symbols, an `#if` would pick a branch silently);
  - a bundle whose served order is not certain (below);
  - a style file included both with and without `CssRewriteUrlTransform`.
- **Each bundle becomes an explicit file list**: what System.Web.Optimization 1.1.3 served with optimizations on,
  computed from the project's files (in `wwwroot` if they have moved there, with their real casing):
  - Read from the 1.1.3 assembly's IL (`AddDefaultIgnorePatterns`, `AddDefaultFileOrderings`,
    `AddDefaultFileExtensionReplacements`, `DefaultBundleOrderer`, `FileExtensionReplacementList`):
    - the ignore list: `*.intellisense.js`, `*-vsdoc.js` and `*.map` always, `*.debug.js` with optimizations on, and
      `*.min.js`/`*.min.css` only with them off;
    - `.min` replacement with optimizations on;
    - the file-set ordering (`reset.css`, `normalize.css`, the jQuery family, `modernizr-*`, Dojo, MooTools,
      Prototype, Ext first, prefix matches sorted, the rest as listed);
    - `*` as one prefix or suffix wildcard in the file name, in one folder.
  - `{version}` uses the expression DragonBundles' ADR 0009 pinned on the real pipeline.
  - Checked against real output: CI's capture of legacy eShop's `/Content/css` (quelvo-corpus `build-legacy.yml`,
    which WebGrease served unminified) holds `bootstrap.min.css`, `custom.css`, `base.css`, `Site.css` in that order,
    and not `bootstrap.css`, which `BundleConfig` lists. That is the list the codemod writes. The captured
    `/bundles/modernizr` holds Modernizr 2.6.2 and then 2.8.3, and `/bundles/jqueryval` holds jQuery Validation and
    then the unobtrusive adapter, as predicted. Re-minified bodies cannot show whether those were read from the `.min`
    files.
  - **Not pinned by the source, so treated as unknown:**
    - whether ordering runs before or after the `.min` replacement;
    - which comparer sorted prefix matches (.NET Framework's default sort is culture-sensitive);
    - the order a wildcard listed files in.

    The codemod computes the list both ways and sorts names ordinally, ignoring case. .NET Framework sorted with
    Windows' culture rules, which weigh punctuation differently (`a-c` before `ab` ordinally, after it there). ASCII
    letters and digits compare the same under both. So the order of two neighbouring names counts as certain only
    when the first character that tells them apart is a letter or digit on both sides. Otherwise, or if the two orders
    of operations disagree, the method is left with a note.
- **Assumption: production ran in Release with optimizations on.** The template's `Web.Release.config` removes
  `debug`. Debug mode served the individual unminified files instead.
- **`Program.cs`:**
  - `AddBundling` turns off `EmitIntegrity` and `EmitDataBundle`, so production tags are what
    `Scripts.Render`/`Styles.Render` wrote and replay compares like with like.
  - When no bundle file has moved to `wwwroot`, `AddBundling` sets `SourceRoot = "."`: DragonBundles reads the files
    from the project folder and serves their top-level folders, and the folders their CSS `url()`s point into. Nothing
    else from that folder is served. A note lists those folders, the `<Content Include>` that `dotnet publish` needs,
    and the static-file folders still not served. When some files are in `wwwroot` and some are not, there is no
    `SourceRoot` (it replaces `wwwroot` for reading), and a note says to move the rest.
  - **CSS `url()`s as legacy served them.** A file listed without `CssRewriteUrlTransform` was served unchanged at
    the bundle URL, so its relative `url()`s resolved against the bundle's folder. Where that differs from the
    file's own folder and the file has relative `url()`s, the registration keeps them: `o => o.RebaseUrls = false`
    when the bundle never used the transform, otherwise `o.KeepUrlsIn.Add(...)` naming the served file (the `.min`
    one where System.Web swapped it in, since DragonBundles throws at startup for a name that is not one of the
    bundle's files).
  - `UseBundling` registers the bundles after `UseStaticFiles` and before `UseRouting`.
  - Bundle names keep their `~/` paths, so the URLs stay.
- **Views:**
  - `@Scripts.Render`/`@Styles.Render` with literal arguments become `<script-bundle name="..." />`/
    `<style-bundle name="..." />`, one tag per argument.
  - An argument that names a project file, not a bundle, becomes the plain tag System.Web rendered for it (whether
    System.Web swapped in a `.min` file there is not verified; the corpus app that does this already names the
    `.min` files).
  - `@Scripts.Url("~/x")`/`@Styles.Url` of a registered bundle becomes `@Bundles.Script("~/x")`/`@Bundles.Style`,
    with `@inject DragonBundles.IBundleUrls Bundles` at the top of the view (not done where the view already uses
    the name `Bundles`). An unknown name would throw, so only registered ones are rewritten.
  - `RenderFormat` and anything unresolved stay, with a note pointing at the tags and `IBundleUrls`.
  - `@using System.Web.Optimization` goes when nothing is left.
- **`views-webconfig-to-viewimports` adds `@addTagHelper *, DragonBundles`** to a `Views/_ViewImports.cshtml` whose
  views use the tags. It writes it into the file it creates, or appends it once to one that exists. That codemod runs
  later and skips folders that already have imports, so `global-asax-program` does not write the file itself.
- **`package-map` maps `Microsoft.AspNet.Web.Optimization` (and `.WebForms`) to `DragonBundles` 0.7.1**, not
  WebOptimizer. When the project does not reference it, a note says to add it.
- **Notes when bundles translate:**
  - bodies differ, because NUglify minifies, not WebGrease;
  - in Development each file gets its own tag, and that is the `.min` file where System.Web served one;
  - with `SourceRoot`, the folders served and the publish item (above);
- **The dependency is the author's own library**, and the bundling recipe says so. If DragonBundles stops being
  maintained, the fallback is plain tags with the same file lists, which the codemod already computes.

## Consequences

- **eShop's MVC solution** (quelvo-corpus `692c504b`, `SYSLIB0011` suppressed by hand): build errors in
  `src/eShopLegacyMVC` go from 9 to 7. All five bundles translate, the views use the tag helpers, and `BundleConfig` is
  deleted. To check that the bundle code and views compile against the real package, a scratch copy was built with the
  7 remaining errors' causes crudely removed. The next errors were all elsewhere (`Server.MapPath`,
  `HostingEnvironment`). A planted error showed views are compiled, and the generated layout binds
  `DragonBundles.ScriptTagHelper` and `StyleTagHelper`.
- **Synthetic apps:** four `BundleConfig`s, none translated, each for a stated reason:
  - two list files the app does not ship;
  - one sets a custom orderer;
  - one uses a CDN.

  NuGet Gallery's views render `.min` files directly and its `Global.asax` is skipped as before. The wide-tier check
  passes on all three corpus folders.
- **Checked at runtime, on 0.7.0 and then 0.7.1** (macOS, whose file system ignores case): the generated `AddBundling`/`UseBundling`
  code for eShop, in a scratch net10.0 app with eShop's `Scripts/`, `Content/`, `fonts/` and `Images/` folders and no
  `wwwroot`, started in Production.
  - All five bundles returned 200. `/Content/css` had Bootstrap, the Montserrat fonts and `main_banner` in the captured
    legacy body's order.
  - The fonts and `images/main_banner.png` that the CSS points at were served; `appsettings.json`, `Program.cs` and
    the project file were 404s.
  - eShop's CSS writes `images/` for the `Images/` folder. DragonBundles matches served folders as the CSS writes them
    (`/Images/...` was a 404), and on Linux the file lookup itself would miss. So the publish include uses the folder's
    real casing, and a note names the mismatch.
  - The three `url()`-keeping shapes the codemod writes (`RebaseUrls = false`, one `KeepUrlsIn`, and several naming a
    `.min` file) compiled against the real overloads. They started without a `KeepUrlsIn` error, and served kept files
    unchanged and the others rebased.
  - A view in the rewritten shape (`@inject DragonBundles.IBundleUrls Bundles` above `@model`, `@Bundles.Script(...)`
    and `@Bundles.Style(...)`) compiled and rendered `?v=` URLs. The one corpus view that calls `Scripts.Url`
    (NuGet Gallery) is not rewritten, because that app's `Global.asax` is skipped.
- **Found in DragonBundles 0.7.0, fixed in 0.7.1:**
  - Its DB0001 analyzer referenced Roslyn 5.12, so the .NET 10 SDK skipped it with warning CS9057 (dragon-bundles #135).
    On 0.7.1 a scratch app builds with no warning, and a `<script-bundle>` without `name` fails the build with DB0001.
  - With `SourceRoot`, the folders served came from rebased `url()`s only, so a kept `url()` into another top-level
    folder was a 404 (#134). 0.7.1 also resolves a kept file's `url()`s from the bundle's folder, and the codemod's
    list of served folders does the same. Checked: a kept `url(../img/leaf.png)` in a `~/Content/css2` bundle now loads
    `/img/leaf.png`.
- **Found in DragonBundles before 0.7.0:** a `<script-bundle>` with a missing or misspelled `name` compiles, because Razor does not
  enforce `required` (dragon-bundles #120, fixed in 0.7.0). The Development-mode `.min` difference is dragon-bundles
  #105's subject. Filed to remove notes this codemod wrote on 0.6.0, all shipped in 0.7.0 and used here: a public
  bundle-URL helper for `Scripts.Url` (#121), reading sources from outside `wwwroot` (#122), and an opt-out of CSS
  `url()` rebasing (#123). Still open: listing each bundle's resolved files on both targets so replay can compare file
  lists instead of bytes (#124).
- **Not done:**
  - moving static files to `wwwroot` (still a recipe; `SourceRoot` covers the bundles until then);
  - Web Forms bundles and `ScriptManager`;
  - `Bundle.config`;
  - checking a bundle's bytes against legacy beyond the captured eShop bundles.
