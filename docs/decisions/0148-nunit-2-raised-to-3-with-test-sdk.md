# 0148: The package map raises NUnit 2 to 3.14.0 and adds the test SDK and adapter, so migrated NUnit tests run

Date: 2026-12-10

## Context

The test stage (ADR 0147) found that the migrated static-context app's test project ran no tests. The SDK-style
conversion carries `NUnit` 2.6.4 over from `packages.config`. NUnit 2 has no adapter for `dotnet test`, and the project
has no `Microsoft.NET.Test.Sdk`, so the project builds, `dotnet test` exits 0, and nothing runs.

The project's 22 tests use only `[TestFixture]`, `[Test]`, `[TestCase]`, `Assert.Throws` and the classic asserts
(`Assert.AreEqual`, `AreNotEqual`, `IsTrue`, `IsFalse`). NUnit 3 keeps the classic asserts. NUnit 4 moved them to
`ClassicAssert`, which would mean rewriting every assert.

## Decision

- **One package map line, applied by `package-map`:**
  - `NUnit` is raised to 3.14.0, the last 3.x, and never lowered.
  - `Microsoft.NET.Test.Sdk` 17.14.1 and `NUnit3TestAdapter` 5.0.0 are added beside it when missing.
  - A project already on NUnit 3 or 4 also gets whichever of the two it lacks, because adapter 5.0.0 runs both.
- **Versions:** these are the ones a real run used. On the migrated static-context app with them, `dotnet build` and
  `dotnet test` (SDK 10.0.405) ran 22 tests and all 22 passed.
- **Not in this step:**
  - NUnit 2 APIs that NUnit 3 removed, such as `[ExpectedException]`, `[TestFixtureSetUp]` and `Assert.IsNullOrEmpty`.
    They show up as compile errors for a later codemod.
  - xUnit and MSTest projects.
  - A library that references NUnit without being a test project also gets the test SDK. None does in the corpus.

## Consequences

- **Ten-entry eval against the baseline: 0 regressions, 1 better, 0 new.**
  - The synthetic static-context app goes from a clean build to passing tests: 22 of 22.
  - Its not-run list is down to replay, and its steps go from 20 to 21 (one solution tested).
  - The baseline is regenerated.
- It's the first entry with real test results in the eval.

## Date

2026-12-10
