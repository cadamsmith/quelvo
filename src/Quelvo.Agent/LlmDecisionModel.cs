namespace Quelvo.Agent;

/// <summary>
/// Stub decision model backed by a regular LLM. It asks for exactly one of the options and
/// refuses to guess when the reply is not one of them, or when there is no whole reply
/// (<see cref="LlmIncompleteException"/>: the model declined, or was cut off). Confidence is not calibrated yet:
/// a valid answer gets a fixed placeholder value, so treat thresholds as provisional.
/// </summary>
public sealed class LlmDecisionModel(ILlmClient llm) : IDecisionModel
{
    public const double UncalibratedConfidence = 0.5;

    public async Task<Decision> DecideAsync(DecisionQuestion question, CancellationToken cancellationToken = default)
    {
        var system = $"You make one narrow judgment ({question.Kind}). "
                     + $"Reply with exactly one of: {string.Join(", ", question.Options)}. No other text.";
        string reply;
        try
        {
            reply = (await llm.CompleteAsync(system, question.Prompt, cancellationToken).ConfigureAwait(false)).Trim();
        }
        catch (LlmIncompleteException)
        {
            return new Decision(null, 0);
        }

        var answer = question.Options.FirstOrDefault(o => o.Equals(reply, StringComparison.OrdinalIgnoreCase));
        return answer is null ? new Decision(null, 0) : new Decision(answer, UncalibratedConfidence);
    }
}
