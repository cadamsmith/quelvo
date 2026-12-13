namespace Quelvo.Agent;

/// <summary>
/// The no-LLM mode (ADR 0134): no model is asked, and every judgment goes to a person. Nothing leaves the machine. It is
/// the mode quelvo runs in until the customer chooses an LLM endpoint.
/// </summary>
public sealed class PersonDecisionModel : IDecisionModel
{
    public Task<Decision> DecideAsync(DecisionQuestion question, CancellationToken cancellationToken = default) =>
        Task.FromResult(new Decision(null, 0));
}
