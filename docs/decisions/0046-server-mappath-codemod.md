# 0046: `Server.MapPath("~/X")` becomes a path under an injected `IWebHostEnvironment`, only where the project says which root

Date: 2026-11-28

## Context

Codemod rank 10 in #26 (eShop MVC log entry 6): ASP.NET Core has no `Server.MapPath`. The hand migration injected
`IWebHostEnvironment` and used `Path.Combine(environment.WebRootPath, "Pics")`, because `Pics/` had moved under
`wwwroot/`. #26 notes the catch: the right root depends on where `X` went, which the static files step
(`static-files-wwwroot`) decides.

In the corpus the calls are `Server.MapPath("~/App_Data/...")` in a controller (the template family's assets
`ReportsController`) and in Web Forms pages and handlers (rewritten to Razor Pages, ADR 0012, so not injected here),
`HttpContext.Current.Server.MapPath(...)` and `HostingEnvironment.MapPath(...)` in static helpers and static methods
(every template family app's `ExportFiles`, NuGet Gallery), `Server.MapPath("~/Pics")` in eShop's `PicController`,
and arguments that are not literals (a setting, a concatenation).

## Decision

`server-mappath` is a project codemod (`IProjectCodemod`), because where `X` lives is a fact about the project folder:

- It rewrites `MapPath` calls on `Server`, `this.Server`, `HttpContext.Server`, `HttpContext.Current.Server` and
  `HostingEnvironment` whose argument is a string literal `"~"` or `"~/X/..."` (no `..`, `.` or backslash).
- The root comes from the snapshot:
  - `"~"` and `"~/"` → `ContentRootPath`: the old application root is the content root.
  - `"~/App_Data/..."` → `ContentRootPath`: IIS never served it, so it never belongs in `wwwroot`.
  - `wwwroot/X` exists and `X` is not at the project root → `WebRootPath`.
  - a `wwwroot` folder exists and `X` stayed at the project root → `ContentRootPath`: the move ran and left it out.
  - anything else (no `wwwroot` yet, `X` in both places, `X` in neither, such as a folder made at run time) → left,
    with a note.
- The call becomes `Path.Combine(_environment.<Root>, "X/...")`, keeping the rest of the path as one string,
  trailing slash included: `MapPath("~/X/")` keeps its trailing separator, so `MapPath("~/X/") + name` still has to
  land inside `X`. `"~"` or `"~/"` joined to more text (`+`, an interpolation hole) is left, because whether
  `MapPath` and `ContentRootPath` end the root in a separator can differ.
- The class gets an `IWebHostEnvironment` the way ADR 0042 gives one an `IConfiguration`, with the same exclusions
  (static, partial or abstract classes, primary constructors, several or non-public constructors, `HttpApplication`
  and Web Forms types, test classes, a name already in use). That logic now lives in one internal helper,
  `ConstructorInjection`, which `configuration-injection` also uses.
- `using Microsoft.AspNetCore.Hosting;` is added, and `using System.IO;` unless the project enables implicit usings.
- A project that is not `Microsoft.NET.Sdk.Web` and has no `Microsoft.AspNetCore.App` reference gets a note: it needs
  the framework reference for `IWebHostEnvironment`.
- Notes go only on calls in classes the codemod could have injected into. Left silently: views, non-literal arguments, and calls a constructor parameter does not reach. They fail to compile
  on ASP.NET Core, which already says where they are.

Guessing the root is worse than leaving the call. A wrong guess compiles and reads or writes the wrong folder at run
time; a left call fails the build.

## Consequences

- Run before the static files move, the codemod rewrites only the root and `App_Data` calls and notes the rest. The
  pipeline has no static files codemod yet, so in the wide-tier check that is all it does.
- First runs, 2026-11-28 (the pipeline up to this codemod, then this codemod, in memory):
  - Template family assets: 1 file changed (`ReportsController`, `App_Data`), plus the framework reference note on
    the old-style project when run alone; the other three apps change nothing. Every `ExportFiles` helper is left
    (static, over `HttpContext.Current`, with a setting as the argument). Those stay a recipe step.
  - eShop legacy MVC: 0 files changed, 1 note (`Pics`: no `wwwroot` yet). After the static files move it would be
    the `WebRootPath` rewrite the hand migration made.
  - NuGet Gallery: 0 files changed, 0 notes; both calls are in static methods.
  - Fat-controller, static-context and Web Forms apps: 0 changed, 0 notes. No wide-tier failures on any of them.
- A changed constructor breaks a `new` of the class at compile time, as in ADR 0042.
- `Path.Combine` would bind to a member named `Path` if the class had one. None in the corpus does; the build would
  show it.
- Update, 2026-12-06: the static files step is now a codemod (`static-files-wwwroot`), and `server-mappath` also
  rewrites `HostingEnvironment.ApplicationPhysicalPath`/`HttpRuntime.AppDomainAppPath` and makes private static callers
  instance methods ([ADR 0081](0081-static-files-to-wwwroot-and-gone-namespace-usings.md)).
