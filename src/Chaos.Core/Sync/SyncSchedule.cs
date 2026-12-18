namespace Chaos.Sync;

public sealed class SyncSchedule(DeckSync sync, TimeProvider? clock = null)
{
    public static readonly TimeSpan PlayLimit = TimeSpan.FromSeconds(10);

    readonly TimeProvider clock = clock ?? TimeProvider.System;
    Task<SyncReport>? current;
    CancellationTokenSource? stop;

    public bool GameRunning { get; private set; }

    public Task<SyncReport> AtStartAsync(string? commonDir, bool gameRunning) =>
        gameRunning ? Task.FromResult(new SyncReport(SyncOutcome.Running)) : RunAsync(commonDir, CancellationToken.None, play: false);

    public async Task<SyncReport> BeforePlayAsync(string? commonDir)
    {
        using var budget = new PlayBudget(PlayLimit, clock);
        await StopAsync();
        return await RunAsync(commonDir, budget.Token, play: true);
    }

    public void GameStarted(string? commonDir = null)
    {
        GameRunning = true;
        stop?.Cancel();
        sync.GameStarted(commonDir);
    }

    public Task<SyncReport> AfterExitAsync(string? commonDir, bool anotherRunning = false)
    {
        GameRunning = false;
        if (anotherRunning)
            return Task.FromResult(new SyncReport(SyncOutcome.Running));
        return RunAsync(commonDir, CancellationToken.None, play: false);
    }

    async Task StopAsync()
    {
        stop?.Cancel();
        if (current is { } running)
            await running;
    }

    async Task<SyncReport> RunAsync(string? commonDir, CancellationToken limit, bool play)
    {
        if (GameRunning)
            return new SyncReport(SyncOutcome.Running);
        await StopAsync();
        using var own = CancellationTokenSource.CreateLinkedTokenSource(limit);
        stop = own;
        var running = RunOnceAsync(commonDir, own.Token, limit, play);
        current = running;
        try
        {
            return await running;
        }
        finally
        {
            if (current == running)
                (current, stop) = (null, null);
        }
    }

    async Task<SyncReport> RunOnceAsync(string? commonDir, CancellationToken cancel, CancellationToken limit, bool play)
    {
        try
        {
            return await sync.RunAsync(commonDir, cancel, play);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new SyncReport(limit.IsCancellationRequested ? SyncOutcome.TimedOut : SyncOutcome.Cancelled);
        }
    }
}
