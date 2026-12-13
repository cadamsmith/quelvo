# 0109: An application root local is split per folder

Date: 2026-12-07

## Context

The owner chose `eshop-modernizing-mvc` as the next entry to make build (owner answer, 2026-12-07). Its eval showed 1
error: `using System.Web.Hosting;` in `CatalogDBInitializer.cs`. It stays because `server-mappath` leaves the one use
behind it with a note (ADR 0081). `AddCatalogItemPictures` stores `HostingEnvironment.ApplicationPhysicalPath` in a
local and builds two paths on it:
- `Path.Combine(contentRootPath, "Pics")`. `static-files-wwwroot` moved `Pics/` to `wwwroot/Pics/`.
- `Path.Combine(contentRootPath, "Setup", "CatalogItems.zip")`. `Setup/` stays in the content root.

No single root is right for both, so the codemod refused. The finished migration in the corpus (`eShopMigratedMVC`)
uses the web root for `Pics` and the content root for `Setup`. eShop's Web Forms solution has the same file.

## Decision

- **`server-mappath` places each use instead of refusing** when the application root is the value of a local and:
  - no other variable or parameter in the method has that name;
  - every use of the local is the first argument of `Path.Combine(local, "Folder", ...)` (or `System.IO.Path.Combine`)
    with a string literal second;
  - every folder's root is known from the project (ADR 0081's rule), and every moved folder the method names is one
    of them.
- The local's value becomes `environment.ContentRootPath`, as before. Only the first argument of each `Path.Combine`
  under a moved folder becomes `environment.WebRootPath`. The rest of the method is untouched.
- Anything else keeps ADR 0081's note: another use of the local, a reassignment, a folder the project does not place,
  a moved folder named elsewhere, or the root used directly rather than through a local.

## Consequences

- `quelvo eval --baseline` against the ADR 0108 baseline: 0 regressions. `eshop-modernizing-mvc` is classed "same".
  Its one error is now `HttpContext.Current` in `Global.asax.cs`'s `WebRequestInfo`, which the `System.Web.Hosting`
  error had masked. The corpus total stays at 195, and the baseline is regenerated for the new failure reason.
- An unmasked eShop build with `WebRequestInfo` patched by hand has 0 errors. That is the next slice.
- Wide tier:
  - eShopModernizing's 2 `server-mappath` notes are gone, one in each solution. The Web Forms solution's diff was read
    by hand.
  - With nothing left using `System.Web.Hosting`, `gone-namespace-usings` changes 3 eShopModernizing projects
    instead of 1.
  - NuGetGallery and synthetic are unchanged. All three pass.
