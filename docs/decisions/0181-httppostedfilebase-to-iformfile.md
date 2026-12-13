# 0181: HttpPostedFileBase becomes IFormFile

Date: 2026-12-10

## Context

`HttpPostedFileBase`, MVC 5's uploaded file, is in five corpus apps: SmartStoreNET (11 files), UC Davis CRP's tests (9),
NuGet Gallery's tests (6), Bonobo Git Server and `ucd-purchasing`. Its members read in the corpus are `FileName` (41
times), `InputStream` (40), `ContentLength` (11) and `ContentType` (4). Some test projects derive from it or mock it.

ASP.NET Core's `IFormFile`:

- `FileName` and `ContentType` have the same names and meaning: the raw values from the upload.
- `Length` is a `long` where `ContentLength` was an `int`.
- `OpenReadStream()` opens a new stream on each call, where `InputStream` was one stream whose position moved.
- `CopyTo(Stream)` takes the place of `SaveAs(path)`.
- Model binding fills an `IFormFile` parameter or property from the file input of its name, and gives null for an input
  left empty, as MVC 5's binder did for `HttpPostedFileBase`.

## Decision

A new codemod, `posted-file-form-file`, runs after `session-state-attribute`:

- **The type is renamed:** `HttpPostedFileBase` or `System.Web.HttpPostedFileBase` → `IFormFile`, wherever it is written
  (parameters, locals, properties, type arguments, `as`/`is`). The file gets `using Microsoft.AspNetCore.Http`.
- **On a name the enclosing member declares as one** (a parameter, local or `foreach` variable):
  - `ContentLength` → `(int)x.Length`, so the code still sees an `int`. It is parenthesized before a member access or
    index.
  - `InputStream` → `x.OpenReadStream()`, only when the member reads it once for that name. Code that reads it twice
    relied on one stream's position; it is left to fail to compile.
  - `x.SaveAs(path);` → `using (var stream = System.IO.File.Create(path)) { x.CopyTo(stream); }`.
- **Left:**
  - a file with a class deriving from `HttpPostedFileBase`, or a `Mock<HttpPostedFileBase>`: test doubles need a
    person;
  - `Request.Files`. `Request.Form.Files` leaves out a file input submitted empty, where MVC 5 listed it with
    `ContentLength` 0, so `Request.Files["x"].ContentLength > 0` would become a null reference. That needs its own
    design. (From ASP.NET Core's form reader, which treats a part with an empty file name as a field; not yet
    measured.)

## Consequences

- **Eval against the ADR 0180 baseline (SDK 10.0.405): 0 regressions, 1 better, 0 new.** The baseline is regenerated.
  - `ucd-purchasing` goes from 20 to 19 distinct errors: its `BulkVendor` action takes an `IFormFile`.
  - `nuget-gallery`, `bonobo-git-server` and `smartstore-net` take one more step each, with their upload code converted.
    Their builds stop on other errors in those projects, so the counts don't move yet.
- Test projects that mock or subclass `HttpPostedFileBase` (CRP's and NuGet Gallery's) are left as they were, for a
  person or a later codemod.
