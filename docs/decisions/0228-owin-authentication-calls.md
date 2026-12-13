# 0228: OWIN authentication calls move to ASP.NET Core, made async through the project; HttpContext.Current in web instance code

Date: 2026-12-13

## Context

On 2026-12-13 the owner chose to translate OWIN authentication to ASP.NET Core authentication (#37, Bonobo end to
end). `GetOwinContext()` appears on 60 lines in 38 files of 7 corpus apps. Most are in Umbraco (17 files), NuGet Gallery (7)
and Bonobo (5), and the authentication manager is the usual reason.

OWIN's `SignIn`, `SignOut` and `Challenge` are synchronous and return nothing. ASP.NET Core's are `Task`-returning
extension methods on `HttpContext`. ADR 0101 rules out blocking on the task, and `forms-signin` only makes a method
async when it is private and all its callers are already async. Every Bonobo call is inside a provider class's override
of `void SignIn(...)` or `void SignOut()`, which an interface declares and controller actions call. Under that rule all
of them would be left.

Bonobo's providers read the request through `HttpContext.Current` in instance methods. ADR 0113 rewrote
`HttpContext.Current` in a web project's static code only, on the grounds that "instance code can inject". No codemod
does that injection. The same reads stay in `GitServiceExecutor`, `ReceivePackParser` and other web-project classes in
the corpus, and fail to compile.

Bonobo also has its own NTLM middleware, an OWIN `AuthenticationHandler` (its `Owin/` folder). The owner chose to keep
it out of the build, with a recipe for porting it, if it stood in the way. It does not stand in the way: the OWIN
packages restore on .NET 10 and that code compiles. It just never runs.

## Decision

- **`owin-authentication-calls`** (a project codemod, after `forms-signin`) rewrites
  `X.GetOwinContext().Authentication.M(...)`. `X` must be a context or request that `AspNetCoreReceivers` knows
  (ADR 0227), or a local set to `X.GetOwinContext().Authentication`.
  - `SignIn(props, identity)` becomes `await ctx.SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), props)`.
    OWIN gave a sign-in to the middleware whose type matched the identity's, so that type is the scheme, not the
    default. `AuthenticationResponseGrant = new AuthenticationResponseGrant(principal, props)` becomes the same call.
  - `SignOut(a, b)` becomes one `await ctx.SignOutAsync(x);` per scheme. `Challenge(props, a)` becomes
    `await ctx.ChallengeAsync(a, props)`, also one per scheme.
  - `Authentication.User` becomes `ctx.User`.
  - Anything else is left, with a note when it is a sign-in, sign-out or challenge. That covers an `IOwinContext`
    passed around, an injected `IAuthenticationManager`, `GetExternalLoginInfoAsync`, and arguments it cannot read.
  - In a file it changes, the `Microsoft.Owin.Security(.Cookies)` usings become ASP.NET Core's, and
    `CookieAuthenticationDefaults.AuthenticationType` becomes `.AuthenticationScheme`. Both are `"Cookies"`.
- **Async through the project.** The method around an awaited call must be one of these:
  - already `async`;
  - a project controller's public action that nothing in the project calls, which becomes `async Task<T>` (ADR 0124);
  - a `void` method that nothing in the project uses other than as a call statement, where each such statement is in
    a method that qualifies in turn.

  A qualifying `void` method changes together with every non-private method of the same name and parameter count in
  the project: the interface member, the abstract member and the overrides. They become `Task` or `async Task`, and
  each call gets `await`. An override whose base is not in the project, a method used as a method group, or one that
  returns a value stops the whole chain: its calls are left with a note.
- **`httpcontext-current-accessor` rewrites a web project's instance code too.** Controllers and the application class
  are left out, because they have the request already. Elsewhere, `CurrentHttpContext.Value` is what ADR 0096 already
  gives a library's instance code. This partly reverses ADR 0113.
- **Two guards, from the eval:**
  - Instance code in `Global.asax.cs` is left. `global-asax-program` translates its helper classes as they are: eShop's
    `?.Request?.RawUrl` stopped building when the holder reached them first.
  - A file that sees another referenced library's holder (a using, or its own namespace) gets
    `global::Ns.CurrentHttpContext.Value`. In SmartStore, a web project's file imported both `SmartStore.Core` and
    `SmartStore.Services`, each with a holder.
- **No codemod for the app's own OWIN middleware.** It compiles and never runs. The `owin-auth-to-aspnetcore-auth`
  recipe says how to port it: Negotiate plus a claims step for plain NTLM or Kerberos, otherwise ASP.NET Core's
  `AuthenticationHandler<T>`. The recipe also covers registering the schemes in `Program.cs`, and choosing them from
  configuration where the app chose a provider at run time.

## Consequences

- Methods of the same name in unrelated classes are changed together. The match is by name and parameter count only,
  because a syntax-only codemod cannot tell which members implement which interface. Awaits keep each call's meaning,
  so the cost is an `async` method with no `await` (warning CS1998) in a class that had no OWIN call.
- An action that became `async Task<ActionResult>` breaks a test in another project that calls it and uses the
  result as an `ActionResult`. The failure is loud.
- Until the schemes are registered (step 2 of the recipe), the app has no authentication handler, and sign-in throws at
  run time. Registering them is a later slice: ModernWorkplaceConcierge, joinrpg, CarrotCake and GeCo register
  cookie and external middleware directly in `Startup`.
- Eval, 2026-12-13: every entry that fails has fewer hidden errors, and none has more.

  | Entry | Hidden errors before | After |
  |---|---|---|
  | Bonobo | 126 | 107 |
  | NuGet Gallery | 2,087 | 2,081 |
  | SmartStore | 11,946 | 11,942 |
  | BlogEngine | 1,671 | 1,667 |
  | YAFNET | 5,060 | 5,057 |
  | Chiro | 395 | 393 |
  | Orchard | 17,888 | 17,887 |

  - The bar goes from 191 causes and 7,486 errors to 191 and 7,438.
  - No regressions.
