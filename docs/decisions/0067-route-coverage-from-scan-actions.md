# 0067: Route coverage in the confidence report comes from scan's action list, matched by URL, and roles are the ones `[Authorize]` names

Date: 2026-12-06

## Context

Milestone 2 (#3, ADR 0063) asks for route coverage in the confidence report: which actions and roles the recordings
exercised and which they missed, from scan's action list. Scan only counted actions. Replay has no notion of roles: a
sign-in profile names test accounts, not what roles they hold.

## Decision

- **Scan lists actions.** `ScanResult.Actions` holds, per public controller method: project, controller (without the
  `Controller` suffix), action, whether it is Web API, HTTP verbs (from `[HttpGet]` and the like, or a Web API method's
  name prefix), attribute route (with `[RoutePrefix]`), the roles from `[Authorize(Roles = ...)]` on the action and its
  controller, and whether a sign-in is required (`[AllowAnonymous]` lifts it). Syntax only, like the size counts.
- **Report matches by URL.** `quelvo report <result> --app <name> --scan <scan.json>` matches each replayed request to
  an action: attribute routes first, then `{controller}/{action}/{id?}` (a bare `/` is `Home/Index`) and, for Web API,
  `api/{controller}/{id?}` by verb. Routes registered in code (`RouteConfig`, `WebApiConfig`) are not read; requests
  they serve show up under "matched to no action", and the report says so. Without `--scan` the section says coverage
  was not measured.
- **Roles are the required ones.** The report groups actions by the role they ask for (or "any signed-in user") and counts
  how many a request reached. It does not claim a user held a role: replay does not know. A user-to-role map in the
  sign-in profile is a possible later step, not built.
- **Numbers come from the scan and the run.** No percentage is computed or shown; counts only.

## Consequences

- Apps with custom route tables will show many unmatched requests until route parsing is added. That is visible, not hidden.
- Areas, `[ActionName]`, `[Route]` on controllers and Web API `[AcceptVerbs]` are not read yet.
- Older scan JSON without `actions` reads fine and gives "no controller actions".
