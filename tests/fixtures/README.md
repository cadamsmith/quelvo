# Test fixtures

Tiny **synthetic** legacy snippets written for this repo. They are inputs for `quelvo scan` and the
analysis tests; nothing here is built or run.

- `LegacyShop/`: an invented MVC 5 + EF6 + Unity shop app (old-style csproj, `packages.config`,
  `Web.config` with two transforms, a Razor view using child actions and `Scripts.Render`) plus one SDK-style
  class library.
- `LegacyPortal/`: an invented portal project that trips the file and pattern rules: ELMAH and CAS client
  packages, a database-first `.edmx`, an `.aspx` view without code-behind, a Web Forms page with code-behind,
  `JavaScriptSerializer`, a Web API controller whose actions return `string`, an `ApiController` subclass without the
  "Controller" suffix, `HttpContext.Current` behind a
  `using` alias and inside `#if`, and a `Web.config` with a machine key, modules and membership providers.
- `MixedRestore/`: an invented old-style project that restores `<PackageReference>` items but still has a stale
  `packages.config` that disagrees with them, a `BinaryFormatter` that also deserializes, and a Razor view with the
  `Html.ActionLink(text, action, null, attributes)` call that changes meaning on ASP.NET Core.
- `LegacyWebForms/`: an invented Web Forms app (ADR 0136): a master page, two pages and a user control with
  code-behind, an `UpdatePanel`, a `SqlDataSource`, a `GridView` with a `BoundField` column, `ViewState[...]` with and
  without `this.`, a control inside `<%-- --%>` (not counted) and one inside `<!-- -->` (counted), a lower-case
  `asp:textbox`, and an MVC-style `.ascx` with no code-behind that the user-control rule must leave alone.
- `OwinFeeds/`: an invented MVC 5 project started through OWIN (`Owin`, `Microsoft.Owin.Host.SystemWeb`, an
  `[assembly: OwinStartup]` class) with Web API (`WebHost`, not the meta-package) and a Web API OData feed package,
  and `Html.ActionLink(text, action, "Controller", attributes)` calls in a view and in helper code (#51, #32).
- `DiContainers/`: three invented projects with no code: an MVC 5 app on Ninject's MVC 5 and WebHost packages
  (`packages.config`), an MVC 5 and Web API 2 app on Autofac's MVC 5 and Web API 2 packages, and a library with only the
  core `Autofac` and `Ninject` packages, which must get no finding (ADR 0137).
- `WindowsApis/`: an invented app that reads the registry, writes the event log, queries WMI and drives an invented
  COM label printer (`[ComImport]`, a ProgID and a `<COMReference>` with a placeholder GUID), and a library with
  look-alikes that must get no finding: a StructureMap-style `Registry` base class and an unused `System.Management`
  reference (ADR 0138).
- `ServicesRemoting/`: an invented back office that serves WCF (`.svc`) and ASMX (an `.asmx` whose class is in
  `App_Code`), self-hosts WCF, uses Remoting, a plugin AppDomain, an MSMQ queue and a Workflow activity, and a library
  of look-alikes that must get no finding: its own `MessageQueue`, `ServiceHost` and `CodeActivity` types, syndication,
  a `[WebMethod]` page method, `AppDomain.CurrentDomain` and a bare `System.ServiceModel` reference (ADR 0140).
- `UncPaths/`: an invented reporting app with UNC paths to invented shares in regular, verbatim and interpolated
  strings, and a library of look-alikes that must get no finding: a JSON escape, a named pipe, a long-path prefix, a
  local path, a URL and a regex (ADR 0142).
- `DynamicDataAdmin/`: an invented Web Forms app with an ASP.NET Dynamic Data admin in `Scaffold/` (a page template
  with an `UpdatePanel` and `ViewState`, a field template) and one page of its own: the admin is reported once as not
  migrated (QV3008) and left out of the Web Forms rules (ADR 0224).

Rules: never copy real customer or third-party code in here, and never put real secrets in a
config fixture. Changing these files changes test expectations and the CI smoke test.
