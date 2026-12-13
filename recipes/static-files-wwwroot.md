# Move static files to wwwroot

## Detect

- `Content/`, `Scripts/`, `fonts/`, `images/` folders at the web project root.
- Views and CSS referencing `~/Content/...` and `~/Scripts/...`.

## Steps

The `static-files-wwwroot` codemod does step 1 for browser assets (styles, scripts, maps, images, fonts) that the old
project listed as `Content` items, before SDK conversion, and lists the other published files it leaves
([ADR 0081](../docs/decisions/0081-static-files-to-wwwroot-and-gone-namespace-usings.md)). `global-asax-program`
writes `UseStaticFiles()`.

1. Move static assets under `wwwroot/`, keeping the same relative paths so URLs do not change. Move what the old
   project published (its `Content` items), not everything on disk.
2. Add `app.UseStaticFiles()` in the right place in the pipeline.
3. Fix references in views, CSS `url(...)` and JavaScript that assumed the old layout.
4. Recreate `web.config` `<staticContent>` settings (MIME types, cache headers) in code.
5. Replace `Server.MapPath("~/X")` with `IWebHostEnvironment.WebRootPath` or `ContentRootPath`, depending on whether
   `X` moved under `wwwroot`. Run the `server-mappath` codemod after the move (ADR 0046): it rewrites literal
   `~/X` paths in classes that can take a constructor parameter, and notes calls it cannot place. It turns
   `HostingEnvironment.ApplicationPhysicalPath` into `ContentRootPath` and notes moved folders built on it
   (ADR 0081), unless the root is a local whose every use is `Path.Combine(root, "Folder", ...)`: then each use under
   a moved folder gets `WebRootPath` (ADR 0109). A path read from a setting, field or variable (or a setting by key with a `??` fallback, ADR 0105) goes through a generated `MapVirtualPath` helper that
   picks the root at run time, and a static helper method gets the environment as a first parameter when every
   caller is instance code that can inject it (ADR 0091). A static helper some static code also calls, whose call was
   `HttpContext.Current.Server.MapPath`, reads the environment from the current request's services once the project
   has the `CurrentHttpContext` holder ([ADR 0126](../docs/decisions/0126-debug-only-httpcontext-and-static-mappath-through-the-request.md)):
   it needed a request before too. What `server-mappath` leaves in static code (in a library, anywhere) goes to
   `hosting-environment-static-accessor`, which writes a `CurrentWebHostEnvironment` holder
   ([ADR 0171](../docs/decisions/0171-hosting-environment-static-accessor.md),
   [ADR 0172](../docs/decisions/0172-caching-shim-hosting-members-static-module-constructors.md)):
   `HostingEnvironment.MapPath` → `CurrentWebHostEnvironment.MapPath`, `ApplicationPhysicalPath` and
   `HttpRuntime.AppDomainAppPath` → its `ApplicationPhysicalPath` (the content root ending in a separator, as before),
   `IsHosted` → `IsConfigured`, and `HttpRuntime.BinDirectory` → `AppContext.BaseDirectory`. The app's `Program.cs`
   calls `CurrentWebHostEnvironment.Configure(app.Environment)`, or a note gives the line. Rewrite other static
   helpers and paths built in place by hand.

## Gotchas

- Paths break: anything not moved returns 404, and anything moved to a new path breaks its references.
- Old projects keep files on disk they never published (`*.intellisense.js`, `index.d.ts`, `-vsdoc.js`). Compare the
  csproj's `Content` items with what lands in `wwwroot`; eShop MVC and Web Forms both had some.
- Files IIS served directly from any folder (downloads, uploaded files, `.html` pages) are no longer served unless they are under `wwwroot` or mapped explicitly.
- Unknown file extensions are not served by default.
- `MapPath` took paths relative to the current request (`"files/a.txt"`, `"/files"`) as well as `~/` paths. The
  generated `MapVirtualPath` helper only takes `~/` paths and throws on the rest, so a setting holding one fails loudly
  at run time rather than writing to the wrong folder.
- `VirtualPathProvider`, `ApplicationVirtualPath` and `HttpRuntime.AppDomainAppVirtualPath` are left with a note.
  The closest are file providers and the request's `PathBase`. `RegisterObject` and `QueueBackgroundWorkItem` go to
  `system-web-hosting-shim` ([ADR 0211](../docs/decisions/0211-hosting-azure-storage-and-checkbox-list-shims.md)).
- The content root is the working directory, and `wwwroot` is copied by `dotnet publish`, not `dotnet build`.
  Started from `bin/`, the app logs `The WebRootPath was not found` and (with WebOptimizer)
  `System.IO.FileNotFoundException: No files found matching exist in an asset /Content/css`. Run from the publish
  folder.
- Data files IIS would have served from the site root (CSVs, XML config like `log4net.xml`) stop being served when
  they stay outside `wwwroot`. Decide on purpose.
- URLs and files become case-sensitive on Linux; see [case-sensitivity-linux](case-sensitivity-linux.md).

## Verify

- Record static file requests as well as pages; replay compares status codes and content types.
- Crawl the migrated pages for asset references that return 404.
