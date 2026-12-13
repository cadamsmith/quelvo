# 0164: An IHttpHandler becomes an endpoint class, mapped where web.config or its .ashx did

Date: 2026-12-10

## Context

`IHttpHandler` was in the eval's failure groups for 3 entries, with 17 errors in BlogEngine.NET alone. The corpus has
22 handler classes: BlogEngine 17, YAF 3, SmartStoreNET 1 (a test fake), and synthetic-webforms 1 (an `.ashx`). All
are the plain shape: `ProcessRequest(HttpContext)` and `IsReusable`, three with a session marker interface
(`IReadOnlySessionState`). There are no async handlers. Their paths are in the web project's web.config
(`system.webServer/handlers` and, often again, `system.web/httpHandlers`) or are the `.ashx` file's own path. BlogEngine's
classes are in `BlogEngine.Core`, and its mappings are in the web project.

The owner chose in a round of questions: endpoint classes with an async method; a note per mapping, with `app.Map`
lines where `global-asax-program` wrote a `Program.cs`.

## Decision

- **A new project codemod, `http-handler-endpoint`,** runs right after `global-asax-program`.
- **The class.** For a non-abstract class whose base list names `IHttpHandler` and that has one plain
  `void ProcessRequest(HttpContext)`:
  - `IHttpHandler`, `IRequiresSessionState` and `IReadOnlySessionState` leave the base list. ASP.NET Core has no
    handler interface, and session is middleware;
  - `IsReusable` goes, from its own comments, keeping any `#region` before it (ADR 0163);
  - `ProcessRequest` becomes `public async Task ProcessRequestAsync(HttpContext context)`, with the body unchanged.
    ASP.NET Core refuses synchronous body writes by default, so a handler has to end up async. Until its writes are
    awaited, the compiler warns that the method doesn't await (CS1998).
  - The body's System.Web calls (`Response.Write`, `OutputStream`, `QueryString`) are left for their own rewrites;
    `request-members` (ADR 0097) takes some. Each class gets a note that says so.
  - Left: abstract handlers, explicit, virtual or override `ProcessRequest`, and `IHttpAsyncHandler`.
- **The mapping.** In a project with a `Web.config` or `.ashx` files, each entry whose type is such a class (in the
  project, or in a project it references) maps it once, even when web.config lists it in both sections:
  - with an exact path and any verb, and a `Program.cs` that `global-asax-program` wrote,
    `app.Map("/path", context => new T().ProcessRequestAsync(context));` goes before `app.Run();`;
  - otherwise there's a note with that line. That covers a wildcard path (`*.js.axd`, which is a route pattern for a
    person to choose), a verb list (`app.MapMethods`), and a project without that `Program.cs` (BlogEngine and YAF,
    whose Web Forms startup `global-asax-program` leaves).

## Consequences

- **Eval against the ADR 0163 baseline (SDK 10.0.405): 0 regressions, 3 better, 0 new** (this batch: ADRs 0164 and
  0165 together). The baseline is regenerated. `blogengine-net` 307 → 289 distinct errors, `synthetic-webforms`
  146 → 143, `smartstore-net` 170 → 169, none with new errors. `yafnet-v2` doesn't move: its handlers are in a project
  the build doesn't reach yet.
- BlogEngine's handlers are converted, and its web project's notes list each `app.Map` line, 17 paths.
