# 0075: A codemod turns Web API 2 controllers into ASP.NET Core controllers, keeping URLs, verbs and body binding where it can and noting the rest

Date: 2026-12-06

## Context

The first eval run (ADR 0074) left eShop's MVC app with 19 build errors once `SYSLIB0011` was suppressed by hand. 7
were in the two Web API 2 controllers (`ApiController`, `IHttpActionResult`, `HttpDelete`) or their config
(`HttpConfiguration`). Milestone 2 (#3) asks to cover the common shapes, Web API among them. The
`webapi2-to-controllers` recipe described the rewrite, but no codemod did it.

Changing the base type alone makes the errors go away and breaks the app silently, in three ways. ASP.NET Core does
not pick an action by verb and method name, so actions lose their URLs. It reads a class parameter from the form and
query, not the body, so a JSON `Post(Dog dog)` binds an empty object. And it writes an `HttpResponseMessage` return
value as a JSON object, not as the response. A codemod that only removes compile errors would make the product's
"compiles but broken" problem worse.

## Decision

- **A project codemod, `webapi2-controllers`**, registered after `mvc-api-moves`. It must be a project codemod because
  the convention route lives in `WebApiConfig` (or wherever `MapHttpRoute` is called), not in the controller.
- **Only classes that derive directly from Web API's `ApiController`** are rewritten: the base written as
  `System.Web.Http.ApiController`, or `ApiController` in a file with `using System.Web.Http;` in a project that declares
  no `ApiController` class of its own. NuGet Gallery has its own MVC base class named `ApiController`, and the first
  version of this codemod rewrote a class built on it. A class built on a rewritten controller gets a note.
  `using System.Web.Http;` becomes `using Microsoft.AspNetCore.Mvc;`, `IHttpActionResult` becomes `IActionResult`,
  and `[FromUri]` becomes `[FromQuery]`.
- **Routes come only from the project's one `MapHttpRoute` template**, when it has the form
  `prefix/{controller}/{id}` (`{controller}/{id}` included). The class gets `[Route("prefix/[controller]")]`, and an
  action with an `id` parameter not read from the body gets `"{id}"` (or `"{id?}"` when the parameter has a default
  or is nullable) on its verb. If the class also has attribute-routed actions, each conventional action instead gets
  the whole template on its verb, so the two do not combine. No template, several templates, or a template with other
  segments (`{action}`, constraints in areas) means verbs only, and a note per controller. A guessed route would
  compile and answer at the wrong URL. `[RoutePrefix]` becomes `[Route]`. An action under it with no `[Route]` was
  reachable only by the convention route in Web API, so it gets a note.
- **Verbs follow Web API's rules:** a Web API verb attribute or `AcceptVerbs`, else the verb the method name starts
  with (case ignored), else POST, Web API's default. Actions are public, non-static, non-override, non-generic
  methods without `[NonAction]`.
- **Actions that clash:** conventional actions in one controller that end up on the same verb and route get a note
  naming them. Web API chose between `Get()` and `GetBySize(Size size)` by the query parameters a request sent.
  ASP.NET Core routing ignores the query and throws `AmbiguousMatchException`, so every such request would be a 500.
  Telling them apart takes a new route, which changes a URL, so the codemod does not pick one. A related change it
  does not note: `GET api/dogs?id=5` used to reach `Get(int id)`, and with `"{id}"` on the route it now reaches `Get()`.
- **Body binding:** a parameter with no source attribute whose type is a class, record or struct declared in the
  project gets `[FromBody]`. Enums and simple types (`string`, numbers, `Guid`, `DateTime`, `TimeSpan`, `Uri`,
  `CancellationToken`) are left alone. Arrays, generic types, types the project does not declare, and actions with
  more than one body parameter get a note.
- **Results:** `InternalServerError()` → `StatusCode(500)`, `StatusCode(HttpStatusCode.X)` →
  `StatusCode((int)HttpStatusCode.X)`, and `ResponseMessage(new HttpResponseMessage(HttpStatusCode.X))` → `NotFound()`,
  `Ok()`, `BadRequest()`, `NoContent()`, `Unauthorized()` or `StatusCode((int)HttpStatusCode.X)`. Any other
  `ResponseMessage(...)`, and every action that returns `HttpResponseMessage`, gets a note.
- **Left for the `Global.asax` → `Program.cs` work:** `WebApiConfig`, the dependency resolver, JSON casing and the XML
  formatter (recipe step 5).

## Consequences

- On eShop's MVC solution (quelvo-corpus `692c504b`, `SYSLIB0011` suppressed by hand), the build errors in
  `src/eShopLegacyMVC` go from 19 to 13. All 6 Web API errors in the two controllers are gone. The 13 left are in
  `Global.asax`, `App_Start` (`WebApiConfig` among them), `CatalogDBInitializer` and one stray
  `System.Runtime.Remoting.Messaging` using in `BrandsController`. The codemod writes one note: `FilesController.Get` returns
  `HttpResponseMessage`. `quelvo eval` still reports 2 errors, because MSBuild stops at `eShopLegacy.Utilities`
  first (ADR 0074).
- The wide-tier check passes on NuGet Gallery, the synthetic apps and eShopModernizing: nothing threw and every
  result was stable. NuGet Gallery has no Web API controllers, and the codemod changes nothing there. On the synthetic
  read-only API, which has 3 route templates (one per area), it writes verbs only, plus 9 notes.
- Area templates (several `MapHttpRoute` calls told apart by namespace) are not mapped yet. That is the next slice if
  more corpus apps use them.
- Detection is syntax only. A base class or parameter type named like a project type but from another namespace is
  treated as the project type.
