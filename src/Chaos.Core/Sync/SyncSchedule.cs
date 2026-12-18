namespace Chaos.Sync;

// What PLAY learned before the game starts. Ticket: null when none was asked for.
public sealed record PlayStart(SyncReport? Pass, TicketResult? Ticket);

public sealed class SyncSchedule(DeckSync sync, TimeProvider? clock = null, LoginLink? login = null)
{
    public static readonly TimeSpan PlayLimit = TimeSpan.FromSeconds(10);

    readonly TimeProvider clock = clock ?? TimeProvider.System;
    Task<SyncReport>? current;
    CancellationTokenSource? stop;

    public bool GameRunning { get; private set; }

    public Task<SyncReport> AtStartAsync(string? commonDir, bool gameRunning) =>
        gameRunning ? Task.FromResult(new SyncReport(SyncOutcome.Running)) : RunAsync(commonDir, CancellationToken.None, play: false);

    public async Task<SyncReport> BeforePlayAsync(string? commonDir, CancellationToken closed = default)
    {
        using var budget = new PlayBudget(PlayLimit, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, closed);
        await StopAsync();
        return await RunAsync(commonDir, limit.Token, play: true);
    }

    // The pass, then the ticket for the game. A closed window stops both.
    public async Task<PlayStart> BeforeStartAsync(string? commonDir, bool pass, bool ticket, CancellationToken closed = default)
    {
        var report = pass ? await BeforePlayAsync(commonDir, closed) : null;
        closed.ThrowIfCancellationRequested();
        var asked = ticket && login is not null ? await login.ForPlayAsync(report, closed) : null;
        closed.ThrowIfCancellationRequested();
        return new PlayStart(report, asked);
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
