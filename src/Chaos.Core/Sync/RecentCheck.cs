namespace Chaos.Sync;

// Reuses a game check for a moment, since a real one scans the process list.
// So a game that starts within that moment can still meet a file move.
sealed class RecentCheck(Func<bool> check, TimeProvider clock)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(1);

    DateTimeOffset? at;
    bool answer;

    public bool Ask()
    {
        var now = clock.GetUtcNow();
        if (at is { } was && now >= was && now - was < Fresh)
            return answer;
        answer = check();
        at = now;
        return answer;
    }
}
