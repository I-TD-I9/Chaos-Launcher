namespace Chaos.Sync;

public sealed class PlayBudget : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly ITimer timer;

    public PlayBudget(TimeSpan total, TimeProvider clock) =>
        timer = clock.CreateTimer(_ => stop.Cancel(), null, total, Timeout.InfiniteTimeSpan);

    public CancellationToken Token => stop.Token;

    public void Dispose()
    {
        timer.Dispose();
        stop.Dispose();
    }
}
