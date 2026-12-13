# 0125: `AuthorizeAttribute` subclasses become authorization filters

Date: 2026-12-07

## Context

This is static-context slice 8, after ADRs 0123 and 0124. static-context guards actions with `[StaffOnly]`,
`[ManagerOnly]` and `[AdminOnly]`. Each derives from an abstract `RoleOnlyAttribute : AuthorizeAttribute`, which:
- overrides `AuthorizeCore` as `base.AuthorizeCore(httpContext) && HasRole()`;
- overrides `HandleUnauthorizedRequest` to challenge a signed-out user;
- otherwise logs the refusal, then answers an Ajax request with a JSON 403 and any other with the `Forbidden` view.

ASP.NET Core's `AuthorizeAttribute` has none of these methods. After ADR 0124 these were all 14 of static-context's
errors in the eval: 3 CS0246 in `RoleFilters.cs` and 11 CS0616 where the attributes are used.

The owner chose an authorization filter over a policy (2026-12-07). A filter keeps the class, its role test and its
refusal answers where they are. A policy would split them between a requirement, a handler and the cookie handler's
access-denied event.

## Decision

- **A new project codemod, `authorize-attribute-filter`,** runs after `action-result-execute`. A class deriving
  directly from `AuthorizeAttribute` becomes `: Attribute, IAuthorizationFilter`. It is converted when it overrides no
  method other than `AuthorizeCore(HttpContextBase)` and `HandleUnauthorizedRequest(AuthorizationContext)`. Its uses do
  not change.
- **Its overrides stay** as its own methods:
  - `protected virtual`, or `private` in a sealed class;
  - taking `HttpContext` and `AuthorizationFilterContext`.

  A generated `OnAuthorization(AuthorizationFilterContext)` does what MVC 5's did:
  - it returns for an action or controller with `[AllowAnonymous]` (from `EndpointMetadata`);
  - otherwise, if `AuthorizeCore` is false, it calls `HandleUnauthorizedRequest`.

  A class that did not override one of them gets the base behaviour inline: signed in, and a challenge.
- **In those methods:**
  - `base.AuthorizeCore(c)` becomes `c.User.Identity?.IsAuthenticated == true`. Its `Roles`/`Users` checks only
    mattered when set, and a class that uses them is refused.
  - `base.HandleUnauthorizedRequest(f);` becomes `f.Result = new ChallengeResult();`. MVC 5 set a 401 that forms
    authentication turned into the sign-in redirect; the challenge on the cookie scheme redirects to the same place.
  - `Request.IsAjaxRequest()` becomes `Request.Headers["X-Requested-With"] == "XMLHttpRequest"`. MVC 5 also accepted
    the value from the query string, form, cookies and server variables.
  - `ActionDescriptor.ControllerDescriptor.ControllerName` and `ActionDescriptor.ActionName` become
    `((ControllerActionDescriptor)f.ActionDescriptor).ControllerName` and `.ActionName`.
  - `new JsonResult { Data = x, JsonRequestBehavior = JsonRequestBehavior.AllowGet }` becomes `new JsonResult(x)`.
    One without `AllowGet` is left, because MVC 5 refused it on a GET, which `mvc-api-moves` treats the same way.
    It is written with the app's MVC JSON options. `global-asax-program` sets those to declared property names unless
    the app's Web API was camel-cased (ADR 0076).
- **Left with a note:**
  - a class that overrides anything else, including `OnAuthorization`;
  - one that uses `Roles`, `Users`, `Order` or `TypeId`, or calls another `base.` method;
  - one with a subclass in the project that overrides `AuthorizeCore`, `HandleUnauthorizedRequest` or
    `OnAuthorization`.

  Each converted class gets a note naming the header-only Ajax test, the JSON options, and the 401 an Ajax request
  gets when signed out.
- `mvc-api-moves` still adds no `Microsoft.AspNetCore.Authorization` using to such a file. This codemod adds the
  usings it needs.

## Consequences

- `quelvo eval --baseline` against the ADR 0124 baseline: 0 regressions.
  - static-context goes from 14 errors to 2, and the total from 168 to 156.
  - The comparison calls static-context "same", not better: the 12 role-filter errors are gone, but 2 errors they
    masked now show (ADR 0082 compares error sets).
  - Those 2 are the `HttpContext` reads in `SiteSettings.cs:46` (under `#if DEBUG`) and `RequestInfo.cs:46` (`MapPath`
    in a static class). They are the same 2 an unmasked build showed after ADR 0124, so nothing else was hidden.
  - The baseline is regenerated.
- Wide tier:
  - synthetic: 1 applicable, 1 changed, 1 note (static-context).
  - NuGetGallery: 2 applicable projects, 1 changed, 3 notes.
    - `ApiScopeRequiredAttribute` (sealed) is converted. Its OWIN challenge in `HandleUnauthorizedRequest` still
      needs a hand port.
    - `ApiAuthorizeAttribute` and `UIAuthorizeAttribute` override `OnAuthorization` and are left.
    - The test project only names them.
  - eShopModernizing: nothing applies.
- Checked at run time on .NET 10. The scratch app used static-context's converted `RoleFilters.cs`, ADR 0123's cookie
  configuration, a global `AuthorizeFilter`, the declared-name JSON options, and `[StaffOnly]` on a controller with one
  `[AllowAnonymous]` action:
  - Signed out: 302 to the sign-in page; with `X-Requested-With`, 401 (as ADR 0123 noted).
  - The `[AllowAnonymous]` action, signed out: 200.
  - Signed in without the role: 200 with the `Forbidden` view. With `X-Requested-With`, 403
    `application/json; charset=utf-8` `{"Success":false,"Message":"You do not have permission to do that."}`.
    The refusal is logged once per request.
  - Signed in with the role: 200.

  The corpus recording (run 47767343673) has 14 exchanges and no refused request, so these answers are not compared
  with the legacy app's.
- A subclass in another project is not seen. A subclass that overrides the converted methods there fails to compile
  rather than silently changing.
