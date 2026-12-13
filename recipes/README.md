# Recipes

Markdown playbooks the agent loads when the analysis detects a pattern. One pattern per file.
Humans doing a migration by hand use them too.

Every recipe has exactly these four `##` sections:

- **Detect**: the signals that say this recipe applies (packages, files, code patterns).
- **Steps**: what to do, in order. Prefer "run codemod X" over prose when a codemod exists.
- **Gotchas**: what goes wrong, especially "compiles but broken" behavior.
- **Verify**: how replay and tests confirm the change is behavior-preserving.

Rules:

- Keep recipes short and specific. If a step is mechanical and repeatable, it should become a codemod.
- Add what you learn from every real migration. Never paste customer code into a recipe.
- A placeholder is a title plus `TODO`. The agent ignores placeholders.
- `tests/Quelvo.Agent.Tests/RecipeTests.cs` checks the file list and the four sections.

Background for all recipes: [docs/migration-knowledge.md](../docs/migration-knowledge.md).
