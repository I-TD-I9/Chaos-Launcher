namespace Chaos.Sync;

// What PLAY learned before the game starts. Ticket: null when none was asked for.
public sealed record PlayStart(SyncReport? Pass, TicketResult? Ticket);

public sealed class SyncSchedule(DeckSync sync, TimeProvider? clock = null, LoginLink? login = null, ProfileFill? fill = null)
{
    public static readonly TimeSpan PlayLimit = TimeSpan.FromSeconds(10);

    readonly TimeProvider clock = clock ?? TimeProvider.System;
    Task<SyncReport>? current;
    CancellationTokenSource? stop;
    Task<FillReport>? filling;
    CancellationTokenSource? fillStop;

    public bool GameRunning { get; private set; }

    // How the last fill ended.
    public FillReport? Filled { get; private set; }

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
    public async Task<PlayStart> BeforeStartAsync(string? commonDir, bool pass, bool ticket, bool banner = false,
                                                  CancellationToken closed = default)
    {
        var report = pass ? await BeforePlayAsync(commonDir, closed) : null;
        closed.ThrowIfCancellationRequested();
        var asked = ticket && login is not null ? await login.ForPlayAsync(report, banner, closed) : null;
        closed.ThrowIfCancellationRequested();
        return new PlayStart(report, asked);
    }

    public void GameStarted(string? commonDir = null)
    {
        GameRunning = true;
        Filled = null;
        stop?.Cancel();
        sync.GameStarted(commonDir);
    }

    // Once the game runs with a ticket, until the login has come and the decks are in place.
    public void StartFill(string? commonDir)
    {
        if (fill is null || commonDir is null || !GameRunning || filling is not null)
            return;
        var own = new CancellationTokenSource();
        fillStop = own;
        filling = FillAsync(commonDir, own.Token);
    }

    public async Task<SyncReport> AfterExitAsync(string? commonDir, bool anotherRunning = false)
    {
        GameRunning = false;
        await StopFillAsync();
        if (anotherRunning)
            return new SyncReport(SyncOutcome.Running);
        var report = await RunAsync(commonDir, CancellationToken.None, play: false);
        return Filled is { Later: > 0 } && report is { Outcome: SyncOutcome.Done, Written: > 0 }
            ? report with { Notes = [.. report.Notes, new SyncNote(SyncNoteKind.Arrived)] }
            : report;
    }

    async Task<FillReport> FillAsync(string commonDir, CancellationToken cancel)
    {
        try
        {
            return Filled = await fill!.RunAsync(commonDir, cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Filled = new FillReport(FillOutcome.Unwritable);
        }
    }

    async Task StopFillAsync()
    {
        fillStop?.Cancel();
        if (filling is { } running)
            await running;
        (filling, fillStop) = (null, null);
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
