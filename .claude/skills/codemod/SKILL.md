---
name: codemod
description: Scaffold a new codemod in src/Quelvo.Codemods with before/after fixtures and the required tests. Use when adding or fixing a deterministic rewrite.
---

# Add a codemod

Cheapest-lever order for an agent failure: new codemod > better recipe > new tool > prompt tweak.

1. **Pick the interface.** `ICodemod` (text in, text out, one file) in `src/Quelvo.Codemods/Codemod.cs`. If it needs
   more than the file it rewrites, use `IProjectCodemod` (`ProjectCodemod.cs`, ADR 0017): `ProjectSnapshot` in,
   `ProjectChanges` out. Model it on `TfmBumpCodemod` (file) or `ViewImportsCodemod` (project).
2. **Rules.** Pure (no I/O), idempotent (applying to the result changes nothing; return the same instance when
   nothing changes), and preserve formatting it does not need to touch. Edit text in place; don't reserialize.
   Give it a kebab-case `Name`.
3. **Register** it in `CodemodPipeline.Default` (`src/Quelvo.Codemods/CodemodPipeline.cs`) in migration order:
   project format first, then code. The pipeline re-applies each result and reports non-idempotent steps.
4. **Fixtures** in `tests/Quelvo.Codemods.Tests/Fixtures/<Name>/`: `before.*` and `after.*` for a file codemod, or
   `before/` and `after/` folders for a project codemod. Fixtures are synthetic; never real code or secrets.
5. **Tests** in `tests/Quelvo.Codemods.Tests/<Name>CodemodTests.cs` (xUnit v3 + Shouldly), at least:
   - before → after
   - idempotent (`Apply(once)` is `ShouldBeSameAs(once)`)
   - inputs it must leave alone (`CanApply` false and the same instance back)
   - edge cases as `[Theory]`s
   New fixture folders must be copied to output; check the csproj globs include them.
6. `dotnet build` (zero warnings, warnings are errors) then `dotnet test --solution Quelvo.slnx`.
7. Update the `docs/architecture.md` Codemods row only if the list of kinds changes, and add an ADR (`adr` skill)
   if the behavior choice is non-obvious. If a recipe covers the pattern, point its Steps at the codemod.
