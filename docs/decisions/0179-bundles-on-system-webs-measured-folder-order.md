# 0179: Bundles follow System.Web's measured folder order; FileSetOrderList.Clear(), IncludeDirectory, helpers and missing includes translate

Date: 2026-12-10

## Context

After ADR 0178, `ucd-purchasing`'s `BundleConfig` was left for several reasons:

- `bundles.FileSetOrderList.Clear()` as its first statement;
- `IncludeDirectory("~/Scripts/public/head", "*.js")` on folders of 2 to 10 scripts;
- `~/Scripts/jquery-{version}.js` (only a `.min` file is on disk) and `~/Scripts/bootstrap.js` (absent), which match
  no file;
- a helper, `RegisterIndividualAssets(bundles)`, that adds more bundles.

Two facts it depended on were unknown, and ADR 0087 refused on them:

- the order a folder's files come in;
- what System.Web did with an `Include` of no file.

The owner chose to measure them in DragonBundles first. DragonBundles ADR 0018 (dragon-bundles #149, #150) pins them
on the real System.Web pipeline in Windows CI:

- A folder's files, from a `*` pattern or `IncludeDirectory`, come in **ordinal, case-insensitive** name order.
- The default orderer then moves its file sets first. With an identity orderer, or `FileSetOrderList` cleared, the
  listing is served as it is.
- An `Include` of a missing file is skipped, and a `{version}` that matches nothing gives an empty bundle. Neither
  throws.

## Decision

In `global-asax-program`'s bundle translation (ADR 0077):

- **A pattern's files are ordered by name, ordinal and case-insensitive,** with no uncertainty check. ADR 0087's
  refusal of a wildcard that matches more than one file in an as-listed bundle is lifted. The comparer
  `DefaultBundleOrderer` uses to sort the matches of a file-set prefix (`jquery-*`) is still unmeasured, so that check
  stays.
- **`FileSetOrderList.Clear()` as the method's first statement** makes every bundle in it as listed, as an identity
  orderer does.
- **`IncludeDirectory(dir, pattern)`** (literals, `searchSubdirectories` absent or `false`) translates as
  `Include(dir + "/" + pattern)`, which ADR 0018 showed serves the same files. With subdirectories it is still
  refused: only one level was measured.
- **An `Include` that matches no file is skipped,** with a note naming it.
- **A bundle left with no files is not registered** when no other project file names its path, with a note. System.Web
  served it empty. What DragonBundles does with a registration of no files is not pinned, and a URL no page uses gains
  nothing from it. When a page or code names it, the method is refused.
- **A call to a helper** (`Helper(bundles);`, a static method of the same class with one `BundleCollection`
  parameter, called nowhere else) is followed into its statements. Its directives and `EnableOptimizations` uses are
  checked like the method's. It is deleted with the method.

## Consequences

- **Eval against the ADR 0178 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 45 to 40 distinct errors. Its `BundleConfig.cs` and `Global.asax.cs` are fully
    translated and deleted, so their `System.Web.Optimization`, `BundleCollection` and `HttpApplication` errors are
    gone.
  - A migration run on a copy registers its 25 bundles in `Program.cs`, with folders in the measured order (in
    `~/bundles/common`, `jquery.validate.js` before `jquery.validate.unobtrusive.js`). It leaves out `~/bundles/jquery`
    and `~/bundles/bootstrap`, whose files are all missing and which no view renders, each with a note.
  - No other entry changed.
- The measured order covers NTFS (DragonBundles ADR 0018). A legacy site that ran on another file system is not
  covered. That is rare for IIS.
