# Subclasses of HttpContextBase, HttpRequestBase and friends

## Detect

- Classes deriving from `HttpContextBase`, `HttpRequestBase`, `HttpResponseBase`, `HttpSessionStateBase` or
  `HttpServerUtilityBase`: fakes for tests or background work (`FakeHttpContext`), placeholders for code that runs
  outside a request, and decorators (`*Wrapper`, `AdjustedRequest`) that change a few members of the real request.
- Build errors CS0534 ("does not implement inherited abstract member") or CS0246 on these classes after
  `http-abstractions` turned `HttpContextBase` into ASP.NET Core's `HttpContext`.

## Steps

1. Find out which kind each class is, from where it is constructed.
2. **Fakes in tests:** delete the fake and build a `DefaultHttpContext` in the test. Set `Request.Path`,
   `Request.Method`, `Request.Headers`, `Request.QueryString` and `Features` as the old constructor did.
   For session, set an `ISessionFeature` with a test `ISession`.
3. **Placeholders outside a request** (background jobs, startup work): stop needing a context. Pass in the values the
   code really reads (base URL, culture, user), or create a scope from `IServiceScopeFactory`. If one is still
   needed, use a `DefaultHttpContext` with `RequestServices` set to that scope's provider.
4. **Decorators of the real request:** ASP.NET Core's request is not meant to be subclassed. Change the value on the
   real request in middleware (`Request.PathBase`, `Request.Path`, a header), or put it in a feature or
   `HttpContext.Items` and read it from there.
5. Delete the old classes when nothing uses them.

## Gotchas

- `DefaultHttpContext` has no session, user or services until you set them. Code that used to get them from the fake's
  constructor gets null.
- A decorator that changed `ApplicationPath` or `Url` for URL generation must now change `PathBase` before routing
  runs. Set later, links come out wrong, but nothing fails to compile.
- Don't keep a placeholder context in a static field: ASP.NET Core's context is per request and isn't thread-safe.

## Verify

- The library compiles with no class deriving from the old abstractions.
- Tests that used the fakes pass with `DefaultHttpContext`.
- Replay pages whose links went through a decorated request (prefixed or tenant URLs): links must match.
