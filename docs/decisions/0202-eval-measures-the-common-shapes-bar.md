# 0202: The eval measures the "Cover the common shapes" bar, and traces CS7069 to its reference

Date: 2026-12-12

## Context

ADR 0201 set the bar for the #3 line "Cover the common shapes": every root cause shared by 3 or more of the six real
apps in scope gets a codemod. It counted 68 such causes with a one-off script. That script had three keying flaws:

- A message that named no type was cut to 50 characters, so unrelated errors (`CS7036`, `CS1503`) looked shared.
- Conversions (`CS1503`) and extension-method misses (`CS1929`) were keyed to the new type, `IUrlHelper` or
  `HttpContext`, not to the old one a codemod replaces (`UrlHelper`, `HttpContextBase`).
- CS7069 ("Reference to type 'X' claims it is defined in 'System.Web'") was merged with the same type missing in source,
  though no source codemod can fix it.

ADRs 0199 and 0201 also said the CS7069 errors come from precompiled packages that reference `System.Web`. That was
not checked.

## Decision

- **The manifest marks the apps in scope.** `commonShapes: true` on NuGet Gallery, Bonobo, SmartStoreNET, Chiro GAP,
  UCD Purchasing and UCD CRP. Scope is not inferred from shapes: BlogEngine has `webapi2` and is Web Forms.
- **`RootCauses` keys every error,** build and hidden, by what it names:
  - a missing type, name or namespace by its simple name (`CS0246`, `CS0103`, `CS0012`; `CS0234` as `Namespace.Name`);
  - a missing member as `Type.Member` (`CS1061`, `CS0117`);
  - a conversion by its target type (`CS1503`), and an extension-method miss by the receiver type it requires (`CS1929`);
  - CS7069 as `Type (in a compiled reference)`, apart from the source cause;
  - anything else by its code and full message.
- **`quelvo eval` prints the bar** after the failure groups: the causes in 3 or more of the entries in scope, their
  errors and how many are in test projects.
- **The hidden-error measurement traces each CS7069 error to its reference.** That reference is the package, `lib/`
  assembly or project whose member the code uses, the one whose signature names the System.Web type. Overloads the
  compiler weighed but didn't pick are included. Results are stored as counts per reference
  (`Hidden.SystemWebReferences`) and printed per entry.

## Consequences

- **The bar as first measured: 75 causes, 6,479 errors (1,577 in test projects), out of 1,387 causes in all.** That
  replaces ADR 0201's 68, as ADR 0201's re-measurement clause allows. The top causes:
  - `HttpContext` (6 apps);
  - `UrlHelper`, `HtmlHelper`, `HttpContextBase (in a compiled reference)`, `System.Web.UI`, `RouteData` (5 apps);
  - `RouteValueDictionary` (4 apps, 937 in source and 915 more in compiled references).
- **CS7069 is mostly MVC 5 itself, not third-party packages.** All 1,425 CS7069 errors in the six apps are traced:
  - 618 come through MVC 5's own assemblies (`System.Web.Mvc`, MVC Futures, Web Pages, Web Optimization), which
    packages such as MvcContrib, Unity.Mvc and FluentValidation.Mvc pull in;
  - 287 through other packages (MvcContrib, UCDArch, RouteMagic, Elmah, ...);
  - 54 through projects in the solution;
  - 466 can't be traced, almost all in SmartStore's Razor views, on calls such as `Url.Action("x")`.

  So the fix is to drop or replace the MVC 5-era packages, not to wait for System.Web-free versions of them.
- ADR 0199's and ADR 0201's sentence that CS7069 "needs replacement packages" stands corrected here.
