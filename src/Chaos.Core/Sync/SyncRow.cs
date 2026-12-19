namespace Chaos.Sync;

// Names: the characters of the last good pass. Null: not known yet.
public readonly record struct SyncRowState(bool? Offered, bool Syncing, bool Failed, IReadOnlyList<string>? Names);

public sealed record SyncRow(bool Shown, string Value)
{
    public const string FailedText = "Couldn't sync. Will try again.";

    public const string NotYet = "Starts the next time you log in to the game";

    public static SyncRow From(SyncRowState state)
    {
        if (state.Offered != true)
            return new SyncRow(false, "");
        string value = state.Syncing ? Messages.Syncing
                       : state.Names is null ? NotYet
                       : state.Failed ? FailedText
                       : state.Names.Count == 0 ? "Synced"
                       : $"Synced: {string.Join(", ", state.Names)}";
        return new SyncRow(true, value);
    }

    public static bool Failure(SyncOutcome outcome) =>
        outcome is SyncOutcome.Unreachable or SyncOutcome.Busy or SyncOutcome.RateLimited or SyncOutcome.TimedOut
            or SyncOutcome.Unwritable or SyncOutcome.NoFolder;
}
