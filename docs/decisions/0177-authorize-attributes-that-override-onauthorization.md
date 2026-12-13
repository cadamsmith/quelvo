# 0177: Authorize attributes that override OnAuthorization become filters with the same check

Date: 2026-12-10

## Context

ADR 0125 converts an `AuthorizeAttribute` subclass that overrides `AuthorizeCore` or `HandleUnauthorizedRequest`, and
leaves one that overrides `OnAuthorization`. After ADR 0176, that left shape was the largest group of errors in the
eval, across two real apps. Each use of a left attribute is a CS0616 ("is not an attribute class"):

- **`ucd-purchasing`, 43.** Five attributes set `filterContext.Result = new HttpUnauthorizedResult(message)` when their
  own check fails, then call `base.OnAuthorization(filterContext)`. Three more derive from one of them and only pass a
  constructor argument.
- **`bonobo-git-server`, 39.**
  - `WebAuthorizeAttribute` declares its own `public new string Roles`, calls `base.OnAuthorization` first, and then
    checks `filterContext.Result is HttpUnauthorizedResult`.
  - `WebAuthorizeRepositoryAttribute` derives from it and overrides `OnAuthorization` the same way.
  - `GitAuthorizeAttribute` overrides `OnAuthorization` without calling the base.

What MVC 5's `AuthorizeAttribute.OnAuthorization` did:

1. it returned when the action or controller had `[AllowAnonymous]`;
2. otherwise, if `AuthorizeCore` was false (by default, not signed in), it called `HandleUnauthorizedRequest`;
3. that set `Result` to `HttpUnauthorizedResult`, replacing anything already there.

A 401 became the sign-in redirect: forms authentication does that in `ucd-purchasing`, OWIN cookie authentication in
Bonobo. That's true even for a user who is signed in.

The owner chose, in a round of questions, to keep the same check, translated. The alternatives were a rewrite to
ASP.NET Core policies, which needs judgment per check and is not a safe codemod, or leaving these to a person.

## Decision

`authorize-attribute-filter` also converts a direct subclass of `AuthorizeAttribute` that overrides
`void OnAuthorization(AuthorizationContext)`:

- **The class** becomes `Attribute, IAuthorizationFilter`, as in ADR 0125.
- **Its `OnAuthorization` stays its own method.** It becomes `public virtual` (`public` in a sealed class) and takes an
  `AuthorizationFilterContext`. Its body is unchanged except for the rewrites below.
- **`base.OnAuthorization(c)` calls a generated `AuthorizeAttributeOnAuthorization(c)`.** It does steps 1 to 3 above.
  It uses the class's own `AuthorizeCore` and `HandleUnauthorizedRequest` when it overrides them, and otherwise
  checks that the user is signed in and sets a `ChallengeResult`. It is `protected`, or `private` in a sealed class,
  and goes right after `OnAuthorization`. It is only generated when the base is called.
- **In these classes, `new HttpUnauthorizedResult(...)` becomes `new ChallengeResult()`, and `is HttpUnauthorizedResult`
  becomes `is ChallengeResult`.**
  - On the cookie scheme a challenge redirects to sign in, as the 401 did. This is ADR 0125's mapping for
    `base.HandleUnauthorizedRequest`.
  - A check like Bonobo's, "did the base refuse?", still asks the same question, because the generated base check sets
    a `ChallengeResult`.
  - A message passed to `HttpUnauthorizedResult` was the status description, which a redirect never showed. It is
    dropped, as ADR 0104 drops status descriptions.
- **A subclass in the project that overrides `OnAuthorization`** keeps `override`, takes an
  `AuthorizationFilterContext`, and gets the same result rewrites. Its `base.OnAuthorization` calls the converted
  parent's virtual method. A subclass that only passes constructor arguments needs no change: its parent is an
  attribute again.
- **A class's own `new` property** (Bonobo's `Roles`) loses `new`, since there is nothing left to hide (CS0109). Its
  own `Roles` or `Users` no longer counts as using `AuthorizeAttribute`'s.
- **Still left, with a note:**
  - a class whose subclass overrides `AuthorizeCore` or `HandleUnauthorizedRequest`;
  - a class whose subclass overrides `OnAuthorization` when the class itself does not, because the generated
    `OnAuthorization` isn't virtual;
  - any other `base.` call or overridden member.
- **Left to fail to compile:** filter-context members ASP.NET Core doesn't have (`Controller`, `RequestContext`). Each
  converted class's note says so. The note also says that properties a DI container set (Unity's `[Dependency]`) are
  not set on an attribute, and that the class should resolve them from `filterContext.HttpContext.RequestServices`.

## Consequences

- **Eval against the ADR 0176 baseline (SDK 10.0.405): 0 regressions, 2 better, 0 new.** The baseline is regenerated.
  - `bonobo-git-server` goes from 66 to 22 distinct errors. All 39 CS0616 are gone, and so is the CS0641 on an
    attribute class.
  - `ucd-purchasing` goes from 101 to 48. All 43 CS0616 are gone.
  - No other entry changed.
- What these apps still have to fix:
  - Bonobo's `GitAuthorizeAttribute` still names `HttpContextBase`.
  - Its Unity filter provider (`FilterAttributeFilterProvider`) has no counterpart.
  - `ucd-purchasing`'s `IpFilter` implements MVC 5's `IAuthorizationFilter` on a `FilterAttribute` by hand, a different
    shape that is not converted here.
- The checks run when they ran before and leave the same results. Replay should show the same users allowed and
  refused, which is the thing to check when either app is first replayed.
- A converted attribute's properties that a DI container used to set are null at run time. Bonobo's
  `[Dependency]` properties are; each note says to resolve services from `RequestServices`.
