namespace Quelvo.Replay;

public sealed class NoOpStateResetter : IStateResetter
{
    public Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
