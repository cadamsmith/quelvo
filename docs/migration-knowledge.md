# Migration knowledge: what breaks

What goes wrong when moving .NET Framework apps to modern .NET. This seeds [`recipes/`](../recipes/) and the
analysis rules; add to it after every real migration.

## Server side

- **`System.Web` is gone.**
  - `HttpContext.Current` → `IHttpContextAccessor` / DI. Recipe: [httpcontext-current](../recipes/httpcontext-current.md)
  - HttpModules/Handlers → middleware. Recipe: [httpmodules-to-middleware](../recipes/httpmodules-to-middleware.md)
  - `Global.asax` events → `Program.cs` / middleware. Recipe: [global-asax-to-program](../recipes/global-asax-to-program.md)
  - Session/Application/Cache semantics differ.
- **Auth.**
  - Forms auth → cookie auth. Recipe: [forms-auth-to-cookie-auth](../recipes/forms-auth-to-cookie-auth.md)
  - Membership/Role providers → ASP.NET Core Identity. Recipe: [membership-to-identity](../recipes/membership-to-identity.md)
  - OWIN authentication → ASP.NET Core authentication. Recipe: [owin-auth-to-aspnetcore-auth](../recipes/owin-auth-to-aspnetcore-auth.md)
  - Windows auth; machine-key-dependent cookies and encryption.
- **DI containers** (Unity, Ninject, Autofac) → built-in DI. Unity.Mvc5 has no modern version.
  Recipe: [di-container-to-builtin](../recipes/di-container-to-builtin.md)
- **Data.**
  - EF6 *does* run on .NET 10. Move to EF Core later, separately; don't combine scope. Recipe: [ef6-on-net10](../recipes/ef6-on-net10.md)
  - LINQ to SQL, typed DataSets, Enterprise Library, heavy stored procs, `TransactionScope`/MSDTC.
- **Config.** `web.config` → `appsettings.json` + options; custom config sections; transforms;
  `ConfigurationManager` used across layers. Recipe: [webconfig-to-appsettings](../recipes/webconfig-to-appsettings.md)
- **Services and remoting.** WCF → CoreWCF or gRPC/REST; ASMX; Remoting; AppDomains.
  Recipes: [wcf-clients](../recipes/wcf-clients.md) (in scope, ADR 0174); [wcf-to-corewcf](../recipes/wcf-to-corewcf.md) (placeholder, servers)
- **Windows-only.** Registry, COM interop, WMI, event log, UNC file paths, case-insensitive paths: routes and
  files become **case-sensitive on Linux**. Recipe: [case-sensitivity-linux](../recipes/case-sensitivity-linux.md)
- **Web Forms** has no ASP.NET Core equivalent → rewrite as Razor Pages ([ADR 0012](decisions/0012-webforms-to-razor-pages.md)),
  keeping behaviour but not Web Forms mechanics ([ADR 0015](decisions/0015-webforms-rewrite-keeps-behaviour-not-mechanics.md)).
  The traps are behaviour that ViewState, event validation and server controls supplied without the code saying so:
  validators that ran only in the browser, read-only fields restored from ViewState, unencoded `Label` output.
  Recipe: [webforms-to-razor-pages](../recipes/webforms-to-razor-pages.md)
- **Runtime text.** Exception messages and culture formats (ICU, not NLS) changed between .NET Framework and .NET 10.
  Nothing fails, but text comparisons do. Recipes: [exception-message-changes](../recipes/exception-message-changes.md),
  [icu-culture-formats](../recipes/icu-culture-formats.md)
- **Other.** Windows Workflow Foundation needs a rewrite; MSMQ → `MSMQ.Messaging`.
- **Project system.** Old-style csproj + `packages.config` → SDK-style + `PackageReference`.
  Recipe: [sdk-style-conversion](../recipes/sdk-style-conversion.md)

## Frontend

The JS/CSS mostly survives; the seams break.

- **Bundling.** `System.Web.Optimization` is gone → `@Scripts.Render`/`@Styles.Render` must be replaced
  (build-time bundler or plain tags). Recipe: [bundling-replacement](../recipes/bundling-replacement.md)
- **Static files** move to `wwwroot`; paths break. Recipe: [static-files-wwwroot](../recipes/static-files-wwwroot.md)
- **Razor.** `Html.Action` child actions → view components; some HTML helpers differ; antiforgery setup changes.
  Recipe: [child-actions-to-view-components](../recipes/child-actions-to-view-components.md)
- **Validation.** Unobtrusive validation wiring changes; client validation can silently stop.
  - `client-validation` rewrites `DataAnnotationsModelValidator<T>` adapters and `IClientValidatable` attributes
    into `data-val-*` attributes written in `AddValidation` ([ADR 0208](decisions/0208-client-validation-codemod.md)).
  - `RegisterAdapter` has no counterpart: register adapters through an `IValidationAttributeAdapterProvider` by hand,
    or they compile and do nothing.
- **JSON.** Recipe: [json-casing-and-dates](../recipes/json-casing-and-dates.md)
  - **Casing:** ASP.NET Core defaults to **camelCase**; old Web API returned **PascalCase** → JS reading
    `data.CustomerName` gets `undefined`.
  - **Dates:** `"/Date(1700000000000)/"` → ISO 8601.
  - **Decimals:** `"12.50"` → `12.5`.
  - **Bare strings from Web API:** a Web API 2 action that returns `string` is content-negotiated (a quoted JSON
    string, or XML). ASP.NET Core writes a returned string as `text/plain` unless the client asks for JSON. The
    body and the `Content-Type` both change, with no compile error. Common where the JSON text is built in a
    stored procedure and passed straight through.
- **SignalR.** SignalR 2 → ASP.NET Core SignalR needs a new JS client.
- **Web Forms.** ViewState, UpdatePanels, `WebResource.axd`/`ScriptResource.axd`, and JS that depends on
  generated IDs (`ctl00_MainContent_txtName`) all break.

## Common in legacy line-of-business apps

Patterns that recur in real in-house MVC apps, and that changed some of the emphasis above:

- **Database-first EDMX is the norm** for EF6 apps, not an edge case. EF6 runs on modern .NET, but the EDMX
  designer and the build step that embeds the model need a workaround in SDK-style projects. Stored procedures
  usually arrive as EDMX function imports, not raw ADO.NET.
- **ELMAH** (error-logging HttpModules plus custom config sections) and a **CAS single sign-on HttpModule** recur
  across apps. Neither has a drop-in ASP.NET Core successor.
- **Internal shared NuGet packages** (auth, layout) are a migration dependency: an app can only move once its
  shared packages have a modern-.NET build. Multi-targeted packages (`net48;net8.0`) are how teams bridge this.
- **MVC with the Web Forms view engine** exists: `.aspx`/`.ascx`/`.master` files used as MVC views with no
  code-behind. It looks like Web Forms in a file listing and is not. Every view still has to be rewritten in Razor.
- **`JavaScriptSerializer` next to Newtonsoft.Json** in one app: two JSON formats to preserve, often feeding a
  client-side binding library that breaks silently on casing changes.
- **`@Scripts.Render` on literal file paths** with no `BundleConfig`: the bundling package used as a tag helper.
- **Fat controllers** with direct EF access and hundreds of `Json(...)` results are common; `Session` use is rare.
- **Antiforgery validation may be missing** on POST actions. A migration must not "fix" this silently: turning
  it on changes behavior, so it is a decision for the owner of the app.
- **Inputs in custom request headers.** Some internal APIs take their parameters from named headers. A recorder
  that redacts unknown headers destroys those requests, so scrubbing needs a per-app allow-list.
- **Authorization done inline.** Role checks as plain method calls inside actions, with few or no attributes.
  Nothing declarative to map, and replay has to cover each role and anonymous access to notice a lost check.
- **A Framework-only shared package can gate many apps.** Auth and layout packages may multi-target while the
  base package (an HttpModule making outbound calls per request) does not.
- **Side effects beyond HTTP:** generated PDFs and spreadsheets, emails, files on local disk, writes to several
  databases in one request without a transaction, and page layouts fetched over HTTP at render time. Replay has to
  stub or snapshot each of these.

## Seen in practice (eShop MVC hand migration, 2026-11-25)

The hand migration of eShopModernizing's MVC app to .NET 10 (`quelvo-corpus`,
`eShopModernizing/eShopMigratedMVC/MIGRATION-LOG.md`, 21 entries) added these. The worst ones compile cleanly:

- **Behaviour changes with no error at all:** `Html.ActionLink(text, action, null, new { @class })` binds to a
  different overload ([html-helper-overloads](../recipes/html-helper-overloads.md)); ASP.NET Core discovers controller
  classes MVC 5 ignored ([controller-discovery](../recipes/controller-discovery.md)); EF 6.5 without code-based
  configuration runs on the deprecated `System.Data.SqlClient` ([ef6-on-net10](../recipes/ef6-on-net10.md)).
- **Failures only at run time:** `ConfigurationManager.AppSettings` compiles and returns null
  ([webconfig-to-appsettings](../recipes/webconfig-to-appsettings.md)); `BinaryFormatter` is removed from the runtime
  ([binaryformatter-payloads](../recipes/binaryformatter-payloads.md)); the content root follows the working
  directory ([static-files-wwwroot](../recipes/static-files-wwwroot.md)).
- **Status codes that change:** a failed anti-forgery check is a 500 in MVC 5 and a 400 in ASP.NET Core
  ([antiforgery-failure-status](../recipes/antiforgery-failure-status.md)).
- **Web API 2** picked actions by verb and method name and offered XML to browsers
  ([webapi2-to-controllers](../recipes/webapi2-to-controllers.md)).
- **Old-style projects can already use `<PackageReference>`**, with a stale `packages.config` beside it that names
  other versions ([sdk-style-conversion](../recipes/sdk-style-conversion.md)).
- **Keeping the container is cheaper than replacing it:** Autofac's ASP.NET Core integration took the app's module
  unchanged ([di-container-to-builtin](../recipes/di-container-to-builtin.md)).

## Why this list matters

These are exactly the "compiles but broken" bugs that replay catches. They also make great marketing examples
(the invoice JSON date + decimal diff is on the landing page; camelCase is the planned second example; see
[site.md](site.md)).

## The long tail

Patterns the big vendor tools tend to skip, and so where Quelvo can win (from [product.md](product.md)): WCF,
HttpModules/Handlers, Session/Application state, Membership/Role providers, Crystal Reports, Remoting,
third-party Web Forms control suites (Telerik/DevExpress/Infragistics), big VB.NET codebases.

## Scanner rules seeded from this

`quelvo scan` currently flags:

- **Packages:** `Microsoft.AspNet.Mvc` (MED), `Unity.Mvc5` (HIGH), `Microsoft.AspNet.Web.Optimization` (LOW),
  `EntityFramework` 6.x (MED), `Microsoft.AspNet.WebApi` (MED), `Microsoft.AspNet.SignalR` (MED), ELMAH (MED),
  `DotNetCasClient` (MED), OWIN (MED), Web API OData (HIGH), Ninject's web integration packages (MED) and Autofac's
  (LOW; core container packages are not flagged, [ADR 0137](decisions/0137-di-container-integration-package-rules.md)).
- **Code patterns (counted):** `HttpContext.Current` in code and views (MED), `JavaScriptSerializer` (MED), Web API
  actions that return `string` (MED), controllers of 1,000+ lines (MED), child actions in views (MED),
  `Scripts.Render`/`Styles.Render` in views (LOW), `ConfigurationManager` (LOW).
- **Windows-only (counted, [ADR 0138](decisions/0138-windows-only-api-rules.md)):** registry access (MED), event log
  (LOW), WMI (MED), COM interop in code (MED), and `<COMReference>` in a project file (HIGH: `dotnet build` stops
  with MSB4803). UNC path literals in C# (MED, [ADR 0142](decisions/0142-unc-path-rule.md)).
- **Services and remoting (counted, [ADR 0140](decisions/0140-services-and-remoting-rules.md)):** WCF self-hosting
  and `.svc` files (HIGH), `.asmx` files (HIGH), Remoting (HIGH), `AppDomain.CreateDomain` (HIGH), Windows Workflow
  Foundation (HIGH), MSMQ (MED).
- **Web Forms (counted, [ADR 0136](decisions/0136-web-forms-assessment-rules.md)):** `asp:` server controls, listed by
  kind (LOW), `ViewState[...]` in code (MED), `UpdatePanel`s (HIGH), data-source controls such as `SqlDataSource`
  (HIGH), user controls (MED) and master pages (LOW) with code-behind.
- **Files:** `.edmx` models (MED), `.aspx` views without code-behind, i.e. the Web Forms view engine (HIGH),
  `.aspx` pages with code-behind, i.e. Web Forms (HIGH).
- **`Web.config` (names and counts only):** machine key (MED), HttpModules registered (MED), forms authentication
  mode (MED), membership/role/profile providers (MED), config transforms (LOW).
- **Effort (relative, [ADR 0141](decisions/0141-relative-effort-estimate.md)):** a band per project and per scan, S
  to XL, from the findings and the project's size. Not hours and not a price tier; uncalibrated until engagements
  log hours.
- **Already modern:** a project on .NET 5 or later but below the target gets a LOW "upgrade, not a migration" note.
- **Size per project:** source lines, views, controllers, actions, largest controller.

Everything else on this page is a candidate rule.
