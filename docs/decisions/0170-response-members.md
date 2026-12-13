# 0170: System.Web response members move, and body writes are awaited only in async functions

Date: 2026-12-10

## Context

ADR 0097's `aspnetcore-request-members` moves request members in libraries on the shared framework, plus
`Response.HeadersWritten`. The other response members were left to fail to compile. BlogEngine.Core uses
`OutputStream` 15 times, `Redirect` 14, `End` 13, `Write` 11, `AppendHeader` 10 and `Cache` 5, most of them in the
handlers that `http-handler-endpoint` turns into endpoint classes with `async Task ProcessRequestAsync` (ADR 0164).

ASP.NET Core refuses synchronous body writes by default, and its `HttpResponse` has no `Write`. The async
equivalents need `await`, which only an `async` function can hold. The owner chose in a round of questions (Status
comment on #3, 2026-12-10): direct equivalents everywhere, awaited writes only inside an `async` method, a note
elsewhere, and `End` and `Cache` left.

## Decision

- **A new codemod, `aspnetcore-response-members`,** in the same projects and files as `aspnetcore-request-members`
  and with the same receivers: `x.Response` for an ASP.NET Core context, or a name declared `HttpResponse`.
  - It is a separate step because it has to run after `http-handler-endpoint`: only then is a handler's
    `ProcessRequestAsync` `async`. `aspnetcore-request-members` runs much earlier, and moving it would reorder
    everything between them.
- **Everywhere:** `OutputStream` → `Body`; `AppendHeader(n, v)` and `AddHeader(n, v)` → `Headers.Append(n, v)`.
  `Headers.Append` and `WriteAsync(string)` are extension methods, so the file imports `Microsoft.AspNetCore.Http`.
- **Only where `await` can go:** a `Write` or `BinaryWrite` call that is a statement, in a function whose innermost
  enclosing method, local function or lambda is `async`, and not inside a `lock` or a query.
  - `Write(s)` → `await Response.WriteAsync(s)`, only when `s` is plainly a string: a string literal, an interpolated
    string, a `ToString()` call, a `+` with a string side, or a name the member or type declares `string`.
    System.Web's `Write` also took `object` and `char`, and `WriteAsync` takes only a string.
  - `BinaryWrite(b)` → `await Response.Body.WriteAsync(b)`.
  - Anywhere else, the call is left with a note naming the line and the async form.
- **Left:** `Redirect` (same name and meaning), `End` and `Cache` (no direct equivalent). They fail to compile, as
  before.

## Consequences

- `OutputStream` → `Body` compiles, but a synchronous write to it (an `XmlWriter` over the stream, say) throws at run
  time unless the app turns on `AllowSynchronousIO`. A compile error would become a run-time failure, so each `Body`
  passed on as an argument (to a writer or a helper) gets a note naming the line. Those calls need a person or a later
  rewrite. BlogEngine's `XmlWriter.Create(context.Response.OutputStream)` handlers are like this.
- Handlers in a web project (`.ashx.cs`) aren't touched: there, as in ADR 0113, only the static code the accessor
  moved is this codemod's.
- **Eval against the ADR 0169 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated:
  only the step counts of `blogengine-net`, `yafnet-v2` and `smartstore-net` change (one more codemod changed them).
  BlogEngine.Core's build still stops at type errors before these files, so the error count doesn't move yet.
- In BlogEngine.Core (a migration of the corpus copy): 13 `OutputStream` reads become `Body`, 9 header calls become
  `Headers.Append`, and 11 writes in converted handlers are awaited (9 `WriteAsync`, 2 `Body.WriteAsync`). 2 writes in
  non-async helper methods (`PingbackHandler`, `SyndicationHandler`) are left with a note. Every one of the 13 `Body`
  reads is passed on to a writer or a helper, so each gets the synchronous-writer note.
