namespace Chaos.Sync;

public static class Messages
{
    public static string Removed(int count) =>
        count == 1 ? "1 deck deleted elsewhere was removed here." : $"{count} decks deleted elsewhere were removed here.";

    public const string Arrived = "Your decks are here now. Press Play again.";

    public const string NoFolder = "Couldn't find the game's save folder. Decks aren't synced this time.";

    const string TimedOutText = "Syncing took too long, so the game uses the decks on this PC.";
    const string UnreachableText = "Couldn't sync your decks. Your other PCs and the website get your changes next time.";
    const string WaitText = "The server asked the launcher to wait. Decks will sync later.";
    const string OutdatedText = "This launcher is too old to sync decks. Update it.";
    const string LockedText = "Your decks are being synced by another launcher window right now. They'll sync next time.";
    const string UnwritableText = "Some deck files couldn't be read or written, so the game may have older decks.";

    public const int LinesMost = 3;

    public const string Syncing = "Syncing decks…";

    public static IReadOnlyList<string> Play(SyncReport report, bool play, bool unwritten, ISet<string> told)
    {
        var lines = new List<(int Weight, string Text)>();
        foreach (var note in report.Notes)
        {
            switch (note.Kind)
            {
                case SyncNoteKind.Arrived:
                    lines.Add((-1, Arrived));
                    break;
                case SyncNoteKind.KeptBoth:
                    lines.Add((0, $"“{note.Name}” differed from the one on the server. Both are kept, and yours is “{note.Text}”."));
                    break;
                case SyncNoteKind.Refused:
                    lines.Add((1, note.Text is null ? $"The server wouldn't take “{note.Name}”."
                                                    : $"The server wouldn't take “{note.Name}”: {note.Text}"));
                    break;
                case SyncNoteKind.BackupFailed:
                    lines.Add((2, $"Couldn't keep a copy of “{note.Name}”, so it wasn't removed or replaced."));
                    break;
                case SyncNoteKind.Damaged:
                    lines.Add((3, $"“{note.Name}” couldn't be read, so it wasn't synced."));
                    break;
                case SyncNoteKind.LeftOut:
                    lines.Add((4, note.Count == 1 ? "1 deck on this PC wasn't synced and stays only here."
                                                   : $"{note.Count} decks on this PC weren't synced and stay only here."));
                    break;
                case SyncNoteKind.NotUpdated:
                    lines.Add((4, note.Count == 1 ? "1 deck couldn't be updated on this PC."
                                                   : $"{note.Count} decks couldn't be updated on this PC."));
                    break;
                case SyncNoteKind.Removed:
                    lines.Add((6, Removed(note.Count)));
                    break;
                case SyncNoteKind.Skipped when told.Add("skipped:" + note.Name):
                    lines.Add((10, $"Couldn't sync the decks of “{note.Name}”: its name can't be used for syncing."));
                    break;
            }
        }
        if (Outcome(report, play, unwritten) is { } outcome)
            lines.Add((5, outcome));
        var ordered = lines.OrderBy(line => line.Weight).Select(line => line.Text).ToList();
        if (ordered.Count <= LinesMost)
            return ordered;
        return [.. ordered.Take(LinesMost - 1), $"and {ordered.Count - (LinesMost - 1)} more."];
    }

    // Lines not seen yet stay under the new ones.
    // A pass that finished everything makes the older status lines untrue, so those go.
    public static IReadOnlyList<string> Merge(IReadOnlyList<string> fresh, IReadOnlyList<string> kept, bool done = false)
    {
        if (done)
            kept = [.. kept.Where(line => !Statuses.Contains(line))];
        if (fresh.Count == 0)
            return kept;
        if (fresh.Any(More))
            return fresh;
        var all = fresh.Concat(kept.Where(line => !More(line) && !fresh.Contains(line))).ToList();
        return all.Count <= LinesMost ? all : [.. all.Take(LinesMost - 1), $"and {all.Count - (LinesMost - 1)} more."];
    }

    static readonly string[] Statuses =
    [
        TimedOutText, UnreachableText, WaitText, OutdatedText, LockedText, NoFolder, UnwritableText,
    ];

    static bool More(string line) => line.StartsWith("and ") && line.EndsWith(" more.");

    // A pass whose secret was refused says nothing: the next Play makes a new one.
    static string? Outcome(SyncReport report, bool play, bool unwritten) => report.Outcome switch
    {
        SyncOutcome.TimedOut => TimedOutText,
        SyncOutcome.Unreachable or SyncOutcome.Busy => UnreachableText,
        SyncOutcome.RateLimited when play => WaitText,
        SyncOutcome.Outdated => OutdatedText,
        SyncOutcome.Locked => LockedText,
        SyncOutcome.NoFolder when play && !unwritten => NoFolder,
        SyncOutcome.Unwritable => UnwritableText,
        _ => null,
    };
}
