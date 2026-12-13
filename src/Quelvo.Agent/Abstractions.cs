using Quelvo.Core;

namespace Quelvo.Agent;

/// <summary>
/// The only door to an LLM. Provider-agnostic: implementations read API keys from
/// environment variables or user-secrets, never from committed files.
/// </summary>
public interface ILlmClient
{
    /// <summary>The model's reply text. Throws <see cref="LlmIncompleteException"/> when there is no whole reply.</summary>
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default);
}

/// <summary>
/// The model gave no whole reply: it declined, or it stopped at the output limit. Thrown rather than returning partial
/// or empty text, so a caller never mistakes it for an answer.
/// </summary>
public sealed class LlmIncompleteException : Exception
{
    public LlmIncompleteException() { }

    public LlmIncompleteException(string message) : base(message) { }

    public LlmIncompleteException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>Why: the provider's stop reason, such as <c>refusal</c> or <c>max_tokens</c>.</summary>
    public string? StopReason { get; init; }
}

public sealed record ToolResult(bool Success, string Output);

/// <summary>Something the agent can call: build, run tests, run a codemod, run replay, read a file...</summary>
public interface ITool
{
    string Name { get; }

    string Description { get; }

    Task<ToolResult> InvokeAsync(IReadOnlyDictionary<string, string> arguments, CancellationToken cancellationToken = default);
}

/// <summary>A markdown playbook from <c>recipes/</c>. Sections: Detect, Steps, Gotchas, Verify.</summary>
public sealed record Recipe(string Name, string Title, string Markdown)
{
    public static IReadOnlyList<string> RequiredSections { get; } = ["Detect", "Steps", "Gotchas", "Verify"];

    public bool HasSection(string section) =>
        Markdown.Split('\n').Any(line => line.TrimEnd().Equals($"## {section}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Placeholders are a title plus "TODO"; the agent must not act on them.</summary>
    public bool IsPlaceholder => !RequiredSections.Any(HasSection);
}

public interface IRecipeLoader
{
    IReadOnlyList<Recipe> LoadAll();

    Recipe? Find(string name);
}

/// <summary>The narrow, typed judgments the agent delegates. Each kind is logged and evaluated separately.</summary>
public enum DecisionKind
{
    DiffMeaningful,
    RecipeSelection,
    BuildErrorCategory,
    AgentLooping,
    SafeToAutoCommit,
}

/// <summary>A closed question: the answer must be one of <see cref="Options"/>.</summary>
public sealed record DecisionQuestion(DecisionKind Kind, string Prompt, IReadOnlyList<string> Options);

public sealed record Decision(string? Answer, double Confidence)
{
    /// <summary>Low confidence goes to a human. The threshold is tuned per decision kind from eval data.</summary>
    public bool NeedsHumanReview(double threshold = 0.8) => Answer is null || Confidence < threshold;
}

/// <summary>
/// Typed answer + confidence. Starts as a plain LLM (<see cref="LlmDecisionModel"/>); a calibrated
/// decision model can be swapped in per kind once logs and evals justify it (see docs/architecture.md).
/// </summary>
public interface IDecisionModel
{
    Task<Decision> DecideAsync(DecisionQuestion question, CancellationToken cancellationToken = default);
}

/// <summary>Raised when the agent is stuck or a change is risky: stop and ask a person.</summary>
public interface IHumanEscalation
{
    Task EscalateAsync(string reason, MigrationStep step, CancellationToken cancellationToken = default);
}
