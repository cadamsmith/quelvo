# 0081: Static files move to `wwwroot`, the application root becomes `ContentRootPath`, and usings of gone namespaces are dropped

Date: 2026-12-06

## Context

After ADR 0080, `quelvo eval` on eShop MVC reported 2 distinct errors (`CS0234` twice, on usings). Errors in usings
hide those in method bodies, and reading the code showed four problems behind them:

- `using System.Runtime.Remoting.Messaging;` in a Web API controller that uses nothing from it;
- `HostingEnvironment.ApplicationPhysicalPath` in `CatalogDBInitializer` (CSV seed files under `Setup/`, pictures
  under `Pics/`), two of the four reads in `private static` methods;
- `Server.MapPath("~/Pics")` in `PicController`, which `server-mappath` (ADR 0046) leaves with a note until static
  files have moved: until then it cannot tell whether `Pics` belongs under `wwwroot` or the content root;
- `HttpContext.Current` in `WebRequestInfo`, a log4net helper in `Global.asax.cs`.

The static files step was a recipe only. Bundles read files from the project folder through DragonBundles'
`SourceRoot = "."` until it existed (ADR 0077). The eShop hand migration (MIGRATION-LOG entries 6, 12 and 19) moved
`Content`, `Scripts`, `fonts`, `Images`, `Pics` and `favicon.ico` under `wwwroot`, left out the files legacy never
published (`*.intellisense.js`, `-vsdoc.js`), read `Setup` from `ContentRootPath` and `Pics` from `WebRootPath`.

Codemods change a snapshot of text; a binary file is held as an empty string and never written back (ADR 0017). A
move expressed as "delete the old path, write the new one" would write every image and font as an empty file.

## Decision

- **Moves are part of `ProjectChanges`.** `Moves` maps an old relative path to a new one and is applied before
  `Files`. The pipeline records every move from its path in the input tree (`PipelineRun.Moves`), and
  `SourceTree.Write` copies those files byte for byte, binary files included, before it writes anything else.
  `quelvo migrate` and the eval runner pass the moves through.
- **`static-files-wwwroot`** runs first, before `sdk-style-conversion`, while the project file still lists its
  `<Content>` items: web publish deployed exactly those, so only they move. An item moves when it is a browser asset
  by extension (styles, scripts, source maps, images, fonts), outside `Views`, `App_Data`, `App_Start`, `App_Code`,
  `App_GlobalResources` and `Properties`, at the same relative path under `wwwroot` (so URLs do not change), with the
  casing it has on disk, and its `Include` is rewritten. Items with a wildcard, a `Link`, an MSBuild property or a path
  outside the project stay, and so does a file whose target exists (with a note). Other published files IIS served
  (`.csv`, `.xml`, `.txt`, `.htm`, `.zip`, ...) stay outside `wwwroot` with a note listing them: whether browsers fetched
  them or the app reads them from disk is a decision. Assets on disk that were not `Content` items stay and are
  counted in a note. Projects that are not web applications, that are SDK-style or that already have a `wwwroot`
  folder are skipped. The `global-asax-program` bundle code already looks in `wwwroot` first, so `SourceRoot`
  disappears from `Program.cs` once the files have moved.
- **`sdk-style-conversion` counts only Content items it really drops**: not those the Web SDK globs again (`wwwroot`,
  views, config, JSON).
- **`server-mappath` rewrites the application root.** `HostingEnvironment.ApplicationPhysicalPath` and
  `HttpRuntime.AppDomainAppPath` become `ContentRootPath`, the old application root, the way `MapPath("~/")` does; a read
  joined to more text with `+` or an interpolation is left, as for `MapPath("~/")`. A read in a method where a string
  literal names a top-level folder that moved under `wwwroot` is left with a note: `ContentRootPath` would compile and
  point at a folder that is gone, and the codemod does not follow paths through variables to split them between the
  two roots. Left, it keeps failing to compile at that line.
- **`server-mappath` makes private static methods instance methods** when that is the only thing standing between a
  call and the injected `IWebHostEnvironment`: the method with the call, and every private static method of the same
  class that calls one of those, lose `static` when every reference to them is in an instance member of that class.
  Anything else (a `Type.Method()` call, a non-private or extension method, an overload, a static field initializer, a
  static class) leaves the whole chain, and the call, as before.
- **`gone-namespace-usings`**, after `server-mappath`, drops a `using` of a namespace that does not exist on .NET 10
  when nothing in the file needs it: each namespace comes with the identifiers that need it. It starts with
  `System.Web.Optimization`, `System.Web.Routing`, `System.Web.Hosting`, `System.Runtime.Remoting.Messaging` and the
  Autofac MVC and Web API integrations; `global-asax-program` now uses the same list (ADR 0079). Aliases, `static` and
  `global` usings stay. A file that still uses a type from the namespace keeps the directive so the error names it.
- **`HttpContext.Current` in `WebRequestInfo` stays agent work.** A log4net helper that read the current request
  lazily has to hold the request it was created for (recipe `httpcontext-current`, Gotchas); that is a judgment call
  about the logging code, not a mechanical rewrite.

## Consequences

- eShop MVC: `quelvo eval` goes from 2 distinct errors to 1, `CS0234` on `using System.Web.Hosting`, which stays because
  `AddCatalogItemPictures` still reads `HostingEnvironment.ApplicationPhysicalPath` (left, see above). Behind it are
  that read and `HttpContext.Current` in `WebRequestInfo`; with the using removed by hand the build reports those two
  and nothing else. The codemods moved 91 files under `wwwroot` (`Content`, `Scripts`, `fonts`, `Images`, `Pics` and
  `favicon.ico`); the file list matches the hand migration's except `Scripts/README.md`, which legacy did not publish
  and the hand migration copied. 3 never-published files stay in place.
  Published from a scratch copy with `WebRequestInfo` stubbed and mock data, `/`, `/Pics/1.png`, `/Content/css`,
  `/bundles/jquery`, `/Content/Site.css`, `/favicon.ico` and a font answered 200, the moved picture is byte for byte the
  original, and `/Scripts/jquery-3.3.1.intellisense.js`, `/Setup/CatalogTypes.csv` and `/log4Net.xml` answered 404, as
  the notes say. The database path was not run (it needs SQL Server).
- `CatalogDBInitializer.AddCatalogItemPictures` builds `Pics` (moved) and `Setup` (not moved) on the same root, so it is
  agent or hand work: the hand migration read `Pics` from `WebRootPath` and `Setup` from `ContentRootPath`.
- The wide-tier check passes on NuGetGallery, the synthetic apps and eShopModernizing. On NuGetGallery the codemod
  moves 132 files (`Areas`, `Content`, `Public`, `Scripts`) and lists data and documentation files that stay.
- A codemod that moves files must report them in `Moves`, not as a delete plus an add, or binary files are lost.
  Callers that write a pipeline's tree must pass `PipelineRun.Moves` to `SourceTree.Write`.
- Moving files breaks references that assumed the old layout outside the web root (a CSS file read from disk by
  path, a `File.Exists` check against the project folder); `server-mappath` covers literal `~/` paths and notes the
  application root, not computed paths.
