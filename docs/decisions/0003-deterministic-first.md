# 0003: Codemods before LLM; no model training

Date: 2026-11-24

## Context

Much of a .NET Framework migration is mechanical (project files, namespaces, package swaps, config). LLMs are
slow, costly and non-repeatable for that work, yet valuable for judgment calls. Training or fine-tuning a model
is expensive and is not where a small team can win.

## Decision

- **Deterministic first, LLM second.** Mechanical changes are Roslyn/XML codemods; every codemod is idempotent and
  tested with before/after fixtures. The LLM handles judgment calls.
- **No model training.** The moat is the eval suite, the codemod and recipe library, and the replay verification engine.
- Improvement comes from the eval loop: run the corpus, cluster failures, fix with the cheapest lever
  (**new codemod > better recipe > new tool > prompt tweak**), re-run, allow no regressions.
- Fine-tuning is out of scope unless thousands of logged runs reveal a narrow high-volume task; even then, try a
  decision model first.
- Narrow judgments go through `IDecisionModel`. Start with a regular LLM. Consider a calibrated decision model
  (such as TypeSafe's Jev) only where logs show a high-volume decision and evals confirm accuracy; its precision
  has been criticized in independent tests. Low confidence goes to human review.
- All LLM access is behind `ILlmClient`, provider-agnostic.

## Consequences

- Runs are cheaper, faster and more repeatable; behavior changes are attributable to a codemod or a recipe.
- More up-front engineering per pattern than "let the model do it".
- Switching LLM providers is a small change.
- Everything must be measurable, so the eval harness is a first-class component, not an afterthought.
