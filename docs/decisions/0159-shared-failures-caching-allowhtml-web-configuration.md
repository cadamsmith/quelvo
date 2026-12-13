# 0159: System.Runtime.Caching gets its package, [AllowHtml] is dropped, and System.Web.Configuration usings go

Date: 2026-12-10

## Context

After ADR 0158, the eval's failure groups that span more than one entry were mostly in Bonobo Git Server and
SmartStoreNET. Bonobo's Global.asax can't move the eval while `global-asax-program` skips it for its OWIN Startup,
so the owner chose a batch of fixes for the shared groups, which the eval measures. Each group was checked for a
deterministic fix:

| Group | Where | Fix |
| --- | --- | --- |
| `System.Runtime.Caching`, `MemoryCache` | Bonobo (`Global.asax.cs`, an OWIN handshake cache), SmartStore.Core (2 files) | the package: a .NET Framework namespace that .NET 10 ships as one |
| `AllowHtml`, `AllowHtmlAttribute` | Bonobo models (2 files), SmartStore.Core (1 file; 80 C# files in all of SmartStoreNET) | drop the attribute |
| `System.Web.Configuration` | Bonobo `SettingsController` (an unused import), SmartStore `WebHelper` (`CompilationSection`) | drop the import where nothing uses it |
| `AuthorizationContext` | Bonobo (an `AuthorizeAttribute` subclass calling `base.OnAuthorization`), SmartStore (a custom `IAuthorizationFilter`) | none: porting a filter's auth behavior is a judgment call |
| `System.Web.Hosting` | Bonobo (`MapPath`), SmartStore.Core (`IsHosted`, `RegisterObject`, `VirtualPathProvider`) | none: no direct equivalents |
| `HttpContextBase` | SmartStore.Core (7 files) | none in this batch |

## Decision

- **A new project codemod, `namespace-packages`,** runs after `httpruntime-cache-to-memorycache`. When an SDK-style
  project's C# code uses a listed namespace (a `using` of it or one below it, or a qualified name starting with it,
  found with Roslyn), it adds the package. The list starts with `System.Runtime.Caching`, at 10.0.15, the release the
  other codemods pin. A build fixer can't do this, because CS0234 names no assembly the way CS1069 does (ADR 0157).
  The source alone shows the need, and that is a codemod's job.
- **A new codemod, `allow-html-drop`,** runs before `mvc-api-moves`. It removes `[AllowHtml]` with no arguments,
  simple or qualified with `System.Web.Mvc`, and the attribute list's whole line when nothing else is in it. A file
  that declares its own `AllowHtmlAttribute` is left. MVC 5's request validation rejected posted values that looked
  like HTML unless the property had `[AllowHtml]`. ASP.NET Core has no request validation, so every property now
  accepts what `[AllowHtml]` let through. Encoded output, which Razor gives by default, is what protects the pages.
  That behavior change comes with the framework, not with this codemod; the report should say so.
- **`gone-namespace-usings` lists `System.Web.Configuration`,** with the types that need it (`WebConfigurationManager`,
  the `*Section` classes and others). A file that names none of them loses the `using`; one that does keeps it, so
  the error points at the use.
- **`AuthorizationContext`, `System.Web.Hosting` and `HttpContextBase` are left** for later work. The first two need
  judgment; the third is large.

## Consequences

- **Eval against the ADR 0158 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `bonobo-git-server`: 315 distinct errors to 301, with no new ones.
  - `smartstore-net`: 188 to 179, with no new ones.
- 73 of SmartStoreNET's 80 C# files with `[AllowHtml]` are in `SmartStore.Web` (71 in its Administration area), which
  the build has not reached yet, so the codemod will matter more there once it builds that far.
