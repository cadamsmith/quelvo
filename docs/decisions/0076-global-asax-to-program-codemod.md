# 0076: A codemod writes Program.cs from what Global.asax and App_Start set up mechanically, and leaves the rest visible

Date: 2026-12-06

## Context

After the Web API codemod (ADR 0075), most of the build errors left in eShop's MVC app were in `Global.asax.cs` and
`App_Start`: 11 of 13 (5 in `Global.asax.cs`, 6 in `App_Start`), with `SYSLIB0011` suppressed by hand. Every MVC 5 app has these files, and an SDK web project
does not build without a `Program.cs`. The `global-asax-to-program` recipe described the move, but no codemod did it.

In the corpus, all 10 `Global.asax` files (eShop's MVC and Web Forms apps and 8 synthetic apps) hold code that needs
judgment: an Autofac container, database setup, `Session_Start`, `Application_BeginRequest` logging,
`Application_Error`. The mechanical part is the `App_Start` classes for routes, filters and Web API.

## Decision

- **A project codemod, `global-asax-program`**, registered after `webapi2-controllers`. It reads the `MapHttpRoute`
  template only once that codemod has put the routes on the controllers.
- **It finds the `App_Start` methods by the calls in `Application_Start`**: a static method of a project class taking a
  `GlobalFilterCollection`, `RouteCollection` or `HttpConfiguration`. Names do not matter.
- **All or nothing per method.** A method goes into `Program.cs` only when every statement in it translates. Then its
  call leaves `Application_Start`, and its file is deleted when that class is all the file holds. Otherwise the method,
  the file and the call stay, with a note naming the lines it could not translate. Nothing is half moved.
- **What translates:**
  - **Filters:** `filters.Add(new T(...))` becomes `options.Filters.Add(new T(...))`, with `AuthorizeAttribute` →
    `AuthorizeFilter`.
  - **MVC routes:** `MapRoute` with literal arguments becomes `MapControllerRoute`, in the same order and with the same
    names. Defaults for URL parameters move into the pattern (`{action=Index}`, `{id?}`; a catch-all stays `{*path}`).
    An empty-string default (the MVC 1 template's way of
    saying optional) becomes `{id?}`. Other defaults stay in `defaults:`. String constraints are kept but anchored as
    `^(value)$`: System.Web matched them that way, and ASP.NET Core's regex constraint is not anchored, so `\d{4}`
    would start matching `x12345y`. `MapMvcAttributeRoutes` becomes
    `MapControllers`. The template's `IgnoreRoute("{resource}.axd/{*pathInfo}")` is dropped, and so is `namespaces:`
    when no two controllers share a name, since it only chose between same-named controllers.
  - **Web API:** `MapHttpAttributeRoutes`, and the convention `MapHttpRoute` once no Web API `ApiController` is left,
    become `MapControllers`.
  - **Dropped from `Application_Start`:** `AreaRegistration.RegisterAllAreas()` in a project with no
    `AreaRegistration` class, and `MvcHandler.DisableMvcResponseHeader = true` (ASP.NET Core never sends that header).
- **`HandleErrorAttribute` is dropped with a note**, not translated. With `customErrors` On or RemoteOnly (the
  default), it showed `Views/Shared/Error.cshtml` with a 500. The equivalent `UseExceptionHandler` needs an error
  endpoint the legacy app never had (recipe gotcha). Keeping the attribute would only keep a compile error. The note
  carries the behaviour.
- **JSON keeps the casing the app sent.** The Web API method's formatter settings are read from the whole method,
  whether or not it translates: a camelCase resolver or naming strategy, and removing the XML formatter. Any other
  formatter or serializer setting gets a note naming its line. They are not read from the rest of the project,
  because a camelCase setting in a custom result class (as in one synthetic app) set no global default. MVC 5 `Json()` and Web API's default formatter wrote property names as
  declared, so `Program.cs` sets `PropertyNamingPolicy = null` and `DictionaryKeyPolicy = null`. If Web API was set to
  camelCase, ASP.NET Core's camelCase default stays, with a note when MVC `Json()` results change casing. MVC `Json()`
  dates (`/Date(ms)/` → ISO 8601) and Web API's XML formatter get notes. This is the "compiles but broken" camelCase
  case the site example on #3 is about, now handled by default.
- **The generated `Program.cs` says it is not finished.** It starts with a header comment naming this ADR and what it
  lacks. It has explicit usings, because converted projects do not enable implicit usings. It calls
  `AddControllersWithViews`, or `AddControllers` for a project with no MVC controllers or views. It calls
  `UseStaticFiles` only when `wwwroot` exists (otherwise a note), and `UseAuthorization` when the app uses
  `[Authorize]`, with a note that no sign-in is configured. When any code or view reads session state, a note says
  `AddSession`/`UseSession` are not added (the legacy timeout and cookie settings decide them). Otherwise the session
  reads `views-webconfig-to-viewimports` rewrites would compile and then throw.
- **`Global.asax.cs` stays, failing to compile, while anything is left in it**, with one note listing what is left.
  It is never hidden from the build: those errors are the honest signal that DI, session, request events and error
  handling still need a home. When nothing is left, it and `Global.asax` are deleted.
- **Skipped with a note:** a project with a `Program.cs` of its own, a static `Main`, an OWIN `Startup` (since ADR 0226: no longer skipped, noted), or Web Forms
  pages (rewritten to Razor Pages, ADR 0012). A `Program.cs` that starts with the codemod's header means it has run,
  so the codemod does nothing.

## Consequences

- **eShop's MVC solution** (quelvo-corpus `692c504b`, `SYSLIB0011` suppressed by hand): build errors in
  `src/eShopLegacyMVC` go from 13 to 9, and the generated `Program.cs` compiles. `RouteConfig`, `FilterConfig` and
  `WebApiConfig` are translated and deleted. The 9 left are in `Global.asax.cs` (5), `BundleConfig` (2),
  `CatalogDBInitializer` (1) and the stray `Remoting` using (1).
- **The 8 synthetic `Global.asax` files:** routes and filters are translated in all six MVC apps. The read-only API
  keeps its `WebApiConfig` (a message handler and other statements), and the Web Forms app is skipped. Every
  `Global.asax.cs` stays, with notes. NuGet Gallery has no `Global.asax` the codemod can use and is unchanged. The
  wide-tier check passes on all three corpus folders.
- Review before the PR caught two ways the first version compiled and then behaved differently. Unanchored route
  constraints matched more URLs than before. And formatter settings were read only from a fully translated
  `WebApiConfig`, so the synthetic read-only API, whose `WebApiConfig` stays for a message handler, was told it
  answered XML when it had removed the XML formatter. Both are fixed and covered by tests.
- Not done: dependency injection (Autofac to the built-in container), bundles, areas (`MapAreaControllerRoute`),
  `Session_Start`, `Application_BeginRequest`, `Application_Error` with `customErrors`, `LowercaseUrls` and other route
  settings, Web API message handlers and filters. Each of these is noted where it occurs.
