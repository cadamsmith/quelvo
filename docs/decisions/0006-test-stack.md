# 0006: xUnit v3 + Shouldly on Microsoft.Testing.Platform

Date: 2026-11-24

## Context

The plan called for xUnit plus one of FluentAssertions or Shouldly, with the choice recorded.

- FluentAssertions moved to a paid commercial license from version 8. Shouldly is free (BSD-3-Clause).
- Current xUnit v3 runs on Microsoft.Testing.Platform (MTP). On the .NET 10 SDK, `dotnet test` no longer supports
  the VSTest target for MTP projects, so the runner must be opted into.

## Decision

- **xUnit v3** (`xunit.v3`) with **Shouldly** for assertions.
- `global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`.
- Shared test settings and packages live in `tests/Directory.Build.props`.

## Consequences

- No licensing cost or risk for a commercial project.
- `dotnet test` takes MTP-style arguments: `dotnet test --solution Quelvo.slnx`, not a bare solution path.
- `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` are not referenced. Add them back only if an IDE's test
  explorer turns out to need them.
- Async tests pass `TestContext.Current.CancellationToken` (an xUnit v3 analyzer enforces it, and warnings are errors).
