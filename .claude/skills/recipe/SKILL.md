---
name: recipe
description: Add or fill in a migration recipe in recipes/ and keep RecipeTests.cs in sync. Use when a real migration teaches a pattern.
---

# Add a recipe

1. One markdown file per pattern in `recipes/<kebab-name>.md`. Exactly four `##` sections, in this order:
   **Detect** (signals: packages, files, code patterns), **Steps** (prefer "run codemod X" over prose when one
   exists), **Gotchas** (especially "compiles but broken" behavior), **Verify** (how replay and tests confirm it).
2. Keep it short and specific. A mechanical, repeatable step should become a codemod (`codemod` skill) instead.
3. Never paste customer or external code. Source material is `docs/migration-knowledge.md`; add what real
   migrations teach. Refer to profiled proprietary apps generically, never by name or origin.
4. A placeholder is a title plus `TODO` only. The agent ignores placeholders.
5. **Update `tests/Quelvo.Agent.Tests/RecipeTests.cs`.** Add the name to the list in
   `Seeded_recipes_are_all_present`. If it is a placeholder, add it to the placeholder list in
   `Every_recipe_has_the_four_sections_unless_it_is_a_placeholder`; when filling in a placeholder, remove it from
   that list.
6. `dotnet test --solution Quelvo.slnx`.
