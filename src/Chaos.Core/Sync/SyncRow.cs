namespace Chaos.Sync;

// Names: the characters of the last good pass. Null: not known yet.
public readonly record struct SyncRowState(bool? Offered, bool On, bool Syncing, bool Failed, IReadOnlyList<string>? Names, bool GameBusy);

public sealed record SyncRow(bool Shown, string Value, string Button, bool ButtonEnabled)
{
    public const string Off = "Off";

    public const string TurnOn = "Turn on";

    public const string TurnOff = "Turn off";

    public const string FailedText = "Couldn't sync. Will try again.";

    public const string NotYet = "Starts the next time you log in to the game";

    public static SyncRow From(SyncRowState state)
    {
        if (state.Offered != true)
            return new SyncRow(false, "", TurnOff, false);
        if (!state.On)
            return new SyncRow(true, Off, TurnOn, true);
        string value = state.Syncing ? Messages.Syncing
                       : state.Names is null ? NotYet
                       : state.Failed ? FailedText
                       : state.Names.Count == 0 ? "Synced"
                       : $"Synced: {string.Join(", ", state.Names)}";
        return new SyncRow(true, value, TurnOff, !state.Syncing && !state.GameBusy);
    }

    public static bool Failure(SyncOutcome outcome) =>
        outcome is SyncOutcome.Unreachable or SyncOutcome.Busy or SyncOutcome.RateLimited or SyncOutcome.TimedOut
            or SyncOutcome.Unwritable or SyncOutcome.NoFolder;
}
