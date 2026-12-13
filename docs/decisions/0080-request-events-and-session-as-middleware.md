# 0080: Session from `<sessionState>`, and `Session_Start`/`Application_BeginRequest` as middleware in a static class

Date: 2026-12-06

## Context

After ADR 0079, `quelvo eval` on eShop MVC reported 3 errors, one of them `HttpApplication` in `Global.asax.cs`: the
class still held `Session_Start` (two session values the layout prints) and `Application_BeginRequest` (log4net
context properties and a debug line). At run time, every MVC page answered 500, because the layout reads session and
`Program.cs` set none up; `global-asax-program` only noted it.

The eShop hand migration (MIGRATION-LOG entry 8) turned both handlers into middleware on a static `MvcApplication`
(the name kept for log4net's logger), ran `BeginRequest` first because legacy ran it for static files too, and ran
`Session_Start` after `UseSession`, only for MVC controllers, because Web API and static files started no session in
legacy. Replay and corpus CI check that shape.

In quelvo-corpus, eight synthetic apps have event handlers in `Global.asax.cs`: `Session_Start` storing `DateTime.Now`
or a value read from `User`, `Application_BeginRequest` setting the thread culture, and `Application_Error`; one of
them is the Web Forms app, which `global-asax-program` skips.

## Decision

- **Session services.** When the app uses session and `Web.config`'s `<sessionState>` is in-process (or absent),
  `Program.cs` gets `AddDistributedMemoryCache()`, `AddSession` with the legacy cookie name (`cookieName`, else
  `ASP.NET_SessionId`) and `IdleTimeout` when `timeout` is not the default 20 minutes, and `UseSession()` after
  `UseRouting`/`UseAuthorization`. Any other mode, or cookieless session, gets a note instead. This replaces the old
  "no AddSession" note. `Web.config` is still in the project when this runs (`webconfig-to-appsettings` runs later).
- **The global class becomes a static class**, all or nothing, when `Application_Start` has nothing left after the
  other translations, every other member is static, and every handler translates. It keeps its name. Each handler
  becomes `public static Task Name(HttpContext context, RequestDelegate next)`, run with `app.Use(Class.Name)`;
  `Application_Start` and `Global.asax` are deleted.
- **`Application_BeginRequest`** keeps its statements and calls `next` after them. It runs right after `Build()`, before
  static files and bundles.
- **`Session_Start`** runs after `UseSession`, for endpoints whose action is on an MVC `Controller`, when the loaded
  session has no keys (a new session). Each statement must be `Session[k] = v` or `HttpContext.Current.Session[k] = v`;
  it becomes `context.Session.SetString(k, ...)`, with `v` as text: a string literal as written, anything else through
  `Convert.ToString(v, CultureInfo.CurrentCulture)`, which is the text a view printed. `ISession` has no indexer, so
  any read that does not print the value fails to compile rather than misbehaving; a note says the values are text.
- **Left with a note**, the class unchanged: a handler that uses `this`, an `HttpApplication` member (`User`,
  `Request`, `Server`, `Session` other than as a store target...), an instance member, `HttpContext.Current`, its
  `sender`/`e`, an early `return`, or a local named `context`, `next` or `action`. Another event handler
  (`Application_Error`, `Session_End`...) or an instance field leaves the class as it is, under the "still holds" note.
- `views-webconfig-to-viewimports` no longer notes a key some C# code stores with `SetString`.

## Consequences

- eShop MVC in `quelvo eval`: from 3 errors to 2 (`CS0234` x2: a `System.Runtime.Remoting.Messaging` using and
  `System.Web.Hosting` in `CatalogDBInitializer`). A lower bound: with those removed by hand, the next layer is
  `HttpContext.Current` in `WebRequestInfo` and `Server.MapPath` in `PicController`.
- Checked at run time on macOS, in a scratch copy with those four removed by hand and `UseMockData=true`, with no session
  code added by hand: `/` answered 200 and set `ASP.NET_SessionId`; `/api/brands` set no cookie; the footer's session
  start time was the same on a second request with the cookie.
- Synthetic: `fat-controller-app` becomes a static class with its culture-setting `BeginRequest` as middleware. The
  other MVC and Web API apps stay, because `Application_Start` still holds other code (an inline container,
  `AutofacConfig.Register()`, Web API areas); two also have `Application_Error`. They get session services where they use
  session.
- Not covered: `<globalization culture>` (noted in the recipe, not translated), `Application_Error`, `Session_End`,
  `Application_EndRequest` and the other events, and the re-executed status-code page the hand migration also skips.
  A value stored with `Convert.ToString` uses the server's culture; replay shows any difference.
- A static class cannot be created or derived from: code that did `new MvcApplication()`, cast
  `HttpContext.ApplicationInstance` to it, or subclassed it in a test project stops compiling. Nothing in quelvo-corpus
  does (its `ApplicationInstance` uses only call `HttpApplication` members), and the project snapshot cannot see test
  projects.
