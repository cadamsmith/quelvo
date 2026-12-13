# 0118: HttpContext through an alias; user agent and server variables as headers

Date: 2026-12-07

## Context

This is static-context slice 2 (ADR 0117). `Infrastructure/RequestInfo.cs` is a static class that reaches the request
through `using Ctx = System.Web.HttpContext;`.
- `httpcontext-current-accessor` left reads through an alias (ADR 0096), so the file kept the alias, and the alias
  was a CS0234. That error hid everything else in the file.
- The unmasked build from ADR 0117 had 6 errors in it once the alias was replaced by hand:
  - `ServerVariables["HTTP_X_FORWARDED_FOR"]`, `UserHostAddress`, `UserAgent`, `ApplicationPath`, `Url`;
  - `Ctx.Current.Server.MapPath(virtualPath)`.

ADR 0096 listed aliases as left but gave no reason. Its decision was about the holder, not aliases.

## Decision

- **`httpcontext-current-accessor` reads through an alias** to `System.Web.HttpContext` (or `global::System.Web.HttpContext`),
  when the alias is used only as `X.Current`.
  - Those reads are moved under the same rules as `HttpContext.Current` (ADRs 0096, 0113).
  - The alias directive is deleted.
  - A read the codemod leaves through the alias is spelled `HttpContext.Current` again: a `.Server` or `.Cache` read,
    an assignment, or instance code in a web project. That is the shape the later codemods and a reader expect.
  - An alias used any other way (as a type, `X.Items`) leaves the file as it was.
- **`aspnetcore-request-members` reads two more members as headers**:
  - `UserAgent` → `(string)request.Headers["User-Agent"]`;
  - `ServerVariables["HTTP_X_Y"]` → `(string)request.Headers["X-Y"]`, for a literal key.
  - Each is wrapped in parentheses when a member is called on it.
  - The `(string)` cast gives null for a missing header, as System.Web did. A repeated header is comma-joined, as for
    the header reads ADR 0097 already moves.
  - Other server variables (`REMOTE_ADDR`, `SERVER_NAME`, ...) and non-literal keys are left: they have no single
    counterpart.

## Consequences

- `quelvo eval --baseline` against the ADR 0117 baseline: 0 regressions and 1 better. static-context goes from 21
  errors to 20 (the alias CS0234). The corpus total goes from 175 to 174, and the baseline is regenerated.
- The unmasked static-context build (same hand stubs as in ADR 0117) goes from 27 errors to 22.
  - `RequestInfo`'s member errors are gone; `RequestInfo` now reads the request through `CurrentHttpContext.Value`.
  - Its `MapPath` is left as `HttpContext.Current.Server.MapPath(virtualPath)`. `server-mappath` does not take it,
    because a static class has no instance to inject the environment into. It is still 1 error.
- Wide tier: the synthetic tree's `aspnetcore-request-members` changes one more project (1 to 2), static-context.
  Every other count is unchanged in all three trees, and all pass.
