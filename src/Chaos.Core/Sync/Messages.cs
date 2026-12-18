namespace Chaos.Sync;

public static class Messages
{
    public static string Removed(int count) =>
        count == 1 ? "1 deck deleted elsewhere was removed here." : $"{count} decks deleted elsewhere were removed here.";

    public const string NoFolder = "Couldn't find the game's save folder. Decks aren't synced this time.";

    public const int LinesMost = 3;

    public const string Waiting =
        "Type this code on Account Settings on the website, then confirm it with Discord. It works for 10 minutes.";

    public const string Syncing = "Syncing decks\u2026";

    public const string NotOffered = "The server doesn't sync decks just now.";

    public const string Unlinked = "This launcher is unlinked. Its decks stay on this PC.";

    public const string UnlinkFailed = "Couldn't end the link from here. End it on Account Settings.";

    public static string Unkept(string reason) => $"Couldn't keep the link on this PC. ({reason})";

    public static string? LinkNote(LinkOutcome outcome) => outcome switch
    {
        LinkOutcome.Linked or LinkOutcome.Outdated => null,
        LinkOutcome.Denied => "The link was refused on the website.",
        LinkOutcome.Expired => "The code ran out. Link again for a new one.",
        LinkOutcome.TooManyLinks => "Your account has as many launchers linked as it may. Unlink one on Account Settings first.",
        LinkOutcome.Off => NotOffered,
        LinkOutcome.Busy => "Too many launchers are linking right now. Try again in a few minutes.",
        _ => "Couldn't reach the server. Try again later.",
    };

    public static string Ended(string? why) => why switch
    {
        "unlinked" => "This launcher was unlinked on the website. Its decks stay on this PC.",
        "password" => "Your game password changed, so the launcher was unlinked. Link it again.",
        "bar" => "The account is barred, so the launcher was unlinked.",
        "discord" => "The Discord account was unlinked, so the launcher was unlinked.",
        "unused" => "The link wasn't used for 90 days and ended. Link again.",
        "operator" => "Staff ended this link.",
        _ => "The link ended. Link again.",
    };

    public static IReadOnlyList<string> Play(SyncReport report, bool play, bool unwritten, ISet<string> told)
    {
        var lines = new List<(int Weight, string Text)>();
        foreach (var note in report.Notes)
        {
            switch (note.Kind)
            {
                case SyncNoteKind.KeptBoth:
                    lines.Add((0, $"\u201c{note.Name}\u201d was also changed somewhere else. Yours is saved as \u201c{note.Text}\u201d."));
                    break;
                case SyncNoteKind.Refused:
                    lines.Add((1, note.Text is null ? $"The server wouldn't take \u201c{note.Name}\u201d."
                                                    : $"The server wouldn't take \u201c{note.Name}\u201d: {note.Text}"));
                    break;
                case SyncNoteKind.BackupFailed:
                    lines.Add((2, $"Couldn't back up \u201c{note.Name}\u201d, so it was left as it is."));
                    break;
                case SyncNoteKind.Damaged:
                    lines.Add((3, $"\u201c{note.Name}\u201d couldn't be read, so it wasn't synced."));
                    break;
                case SyncNoteKind.LeftOut:
                    lines.Add((4, note.Count == 1 ? "1 deck file on this PC was left out of syncing."
                                                   : $"{note.Count} deck files on this PC were left out of syncing."));
                    break;
                case SyncNoteKind.NotUpdated:
                    lines.Add((4, note.Count == 1 ? "1 deck couldn't be updated on this PC."
                                                   : $"{note.Count} decks couldn't be updated on this PC."));
                    break;
                case SyncNoteKind.Removed:
                    lines.Add((6, Removed(note.Count)));
                    break;
                case SyncNoteKind.Skipped when told.Add("skipped:" + note.Name):
                    lines.Add((10, $"Skipped \u201c{note.Name}\u201d: its folder name can't be used for syncing."));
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

    static string? Outcome(SyncReport report, bool play, bool unwritten) => report.Outcome switch
    {
        SyncOutcome.TimedOut => "Syncing took too long. The game started with the decks on this PC.",
        SyncOutcome.Unreachable or SyncOutcome.Busy => "Couldn't sync your decks. They'll sync next time.",
        SyncOutcome.RateLimited when play => "The server asked the launcher to wait. Decks will sync later.",
        SyncOutcome.Ended => Ended(report.Why),
        SyncOutcome.Outdated => "This launcher is too old to sync decks. Update it.",
        SyncOutcome.Locked => "Another launcher is syncing decks. Yours will sync next time.",
        SyncOutcome.NoFolder when play && !unwritten => NoFolder,
        SyncOutcome.Unwritable => "Some deck files couldn't be read or written, so the game may have older decks.",
        _ => null,
    };
}
