# 0234: Synchronous I/O is allowed for a request whose body is handed on

Date: 2026-12-13

## Context

IIS let code read and write the request and response streams synchronously. Kestrel does not: a synchronous `Write`
or `Read` throws `InvalidOperationException` unless the server or the request allows it.

ADR 0170 moved `Response.OutputStream` to `Body`. Where the stream is passed on, to an `XmlWriter`, a `StreamWriter` or
a delegate, it only added a note. Those calls compile, then fail on their first request:
- Bonobo's git endpoints stream git's output into the response through a delegate. They also read the pushed pack
  from the request body synchronously in the same delegate. Clone and push fail without this.
- BlogEngine's feed and sitemap handlers write through an `XmlWriter`.

The alternatives were these:
- keep the note, and leave each writer to be rewritten as async by hand;
- buffer the output in memory and copy it asynchronously, which holds a whole git clone in memory;
- allow synchronous I/O for that request.

The owner chose the last.

## Decision

Where `response-members` moves an `OutputStream` passed as an argument, and the call is a statement in a block, it
inserts a statement before it:

```csharp
response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
```

The statement goes in once per block and response, with a note on the line. Only that request allows synchronous
I/O, reads included; the server-wide default stays off. A stream passed on outside a block (an expression-bodied
member) keeps ADR 0170's note.

## Consequences

- The code works as it did under IIS. The probe app wrote through a `StreamWriter` on .NET 10 with the flag set.
- A thread waits while the synchronous code writes, as under IIS. Kestrel's default exists because blocked threads
  hurt throughput under load. The note says that the writer's async methods would free the thread.
- ADR 0170's note stays for the cases this does not reach.
- `quelvo eval --baseline`, with the rest of the PR: 0 regressions. The setting compiles where it is inserted; that it
  is needed shows only at run time, which the eval does not reach yet.
