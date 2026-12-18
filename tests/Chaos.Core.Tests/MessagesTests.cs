using Chaos.Sync;

namespace Chaos.Tests;

public sealed class MessagesTests
{
    [Fact]
    public void DecksRemovedHereAreCounted()
    {
        Assert.Equal("1 deck deleted elsewhere was removed here.", Messages.Removed(1));
        Assert.Equal("3 decks deleted elsewhere were removed here.", Messages.Removed(3));
        Assert.Equal("2 decks deleted elsewhere were removed here.",
                     Assert.Single(Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Removed, Count: 2)))));
    }

    static IReadOnlyList<string> Play(SyncReport report, bool play = true, bool unwritten = false, HashSet<string>? told = null) =>
        Messages.Play(report, play, unwritten, told ?? []);

    static SyncReport Report(SyncOutcome outcome, params SyncNote[] notes) => new(outcome) { Notes = notes };

    [Fact]
    public void ACleanPassSaysNothing() => Assert.Empty(Play(Report(SyncOutcome.Done)));

    [Fact]
    public void M20SaysAnotherLauncherIsSyncing()
    {
        foreach (bool play in new[] { true, false })
            Assert.Equal("Another launcher is syncing decks. Yours will sync next time.", Assert.Single(Play(Report(SyncOutcome.Locked), play)));
    }

    [Fact]
    public void M6SaysSomewhereElse()
    {
        string line = Assert.Single(Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.KeptBoth, "deck1", Text: "deck1~2"))));
        Assert.Equal("\u201cdeck1\u201d was also changed somewhere else. Yours is saved as \u201cdeck1~2\u201d.", line);
    }

    [Fact]
    public void M10AddsNoPeriod()
    {
        string line = Assert.Single(Play(Report(SyncOutcome.Done,
                                                new SyncNote(SyncNoteKind.Refused, "big", Text: "A character keeps at most 50 decks."))));
        Assert.Equal("The server wouldn't take \u201cbig\u201d: A character keeps at most 50 decks.", line);
        Assert.Equal("The server wouldn't take \u201cbig\u201d: no period",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Refused, "big", Text: "no period")))[0]);
    }

    [Fact]
    public void M10WithoutTheServersWordsStillSaysWhichDeck()
    {
        Assert.Equal("The server wouldn't take \u201cbig\u201d.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Refused, "big")))[0]);
    }

    [Fact]
    public void TheOtherDeckMessagesAreTheSpecs()
    {
        Assert.Equal("Couldn't back up \u201ckaiba\u201d, so it was left as it is.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.BackupFailed, "kaiba")))[0]);
        Assert.Equal("\u201ckaiba\u201d couldn't be read, so it wasn't synced.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Damaged, "kaiba")))[0]);
        Assert.Equal("1 deck file on this PC was left out of syncing.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.LeftOut, Count: 1)))[0]);
        Assert.Equal("4 deck files on this PC were left out of syncing.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.LeftOut, Count: 4)))[0]);
        Assert.Equal("1 deck couldn't be updated on this PC.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.NotUpdated, Count: 1)))[0]);
        Assert.Equal("3 decks couldn't be updated on this PC.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.NotUpdated, Count: 3)))[0]);
    }

    [Fact]
    public void PlayLineHoldsThreeLinesAndAndNMore()
    {
        var notes = new[]
        {
            new SyncNote(SyncNoteKind.LeftOut, Count: 2),
            new SyncNote(SyncNoteKind.Damaged, "c"),
            new SyncNote(SyncNoteKind.BackupFailed, "b"),
            new SyncNote(SyncNoteKind.Refused, "r", Text: "No."),
            new SyncNote(SyncNoteKind.KeptBoth, "k", Text: "k~2"),
        };
        var lines = Play(Report(SyncOutcome.Done, notes));
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("\u201ck\u201d was also changed", lines[0]);
        Assert.StartsWith("The server wouldn't take", lines[1]);
        Assert.Equal("and 3 more.", lines[2]);
        Assert.Equal(3, Play(Report(SyncOutcome.Done, notes[..3])).Count);
        Assert.DoesNotContain("more", Play(Report(SyncOutcome.Done, notes[..3]))[2]);
    }

    [Fact]
    public void M11NotAtLauncherStart()
    {
        var report = Report(SyncOutcome.NoFolder);
        Assert.Empty(Play(report, play: false));
        Assert.Equal("Couldn't find the game's save folder. Decks aren't synced this time.", Assert.Single(Play(report, play: true)));
        Assert.Empty(Play(report, play: true, unwritten: true));
    }

    [Fact]
    public void M3OnlyAtAPlay()
    {
        var report = Report(SyncOutcome.RateLimited);
        Assert.Empty(Play(report, play: false));
        Assert.Equal("The server asked the launcher to wait. Decks will sync later.", Assert.Single(Play(report)));
    }

    [Theory]
    [InlineData(SyncOutcome.TimedOut, "Syncing took too long. The game started with the decks on this PC.")]
    [InlineData(SyncOutcome.Unreachable, "Couldn't sync your decks. They'll sync next time.")]
    [InlineData(SyncOutcome.Busy, "Couldn't sync your decks. They'll sync next time.")]
    [InlineData(SyncOutcome.Outdated, "This launcher is too old to sync decks. Update it.")]
    public void TheFailuresAreTheSpecs(SyncOutcome outcome, string text) => Assert.Equal(text, Assert.Single(Play(Report(outcome))));

    [Fact]
    public void APassThatPlayCancelledSaysNothing() => Assert.Empty(Play(Report(SyncOutcome.Cancelled)));

    [Fact]
    public void AnEndedLinkIsTheLineForItsReason() =>
        Assert.Equal("The account is barred, so the launcher was unlinked.",
                     Assert.Single(Play(new SyncReport(SyncOutcome.Ended, Why: "bar"))));

    [Fact]
    public void ThingsToldOncePerRunAreNotToldAgain()
    {
        var told = new HashSet<string>();
        var report = Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Skipped, "Zero"));
        var first = Play(report, told: told);
        Assert.Equal(["Skipped \u201cZero\u201d: its folder name can't be used for syncing."], first);
        Assert.Empty(Play(report, told: told));
        Assert.Single(Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Skipped, "Zed")), told: told));
    }

    [Fact]
    public void LinkNotesAreTheLauncherWords()
    {
        Assert.Null(Messages.LinkNote(LinkOutcome.Linked));
        Assert.Null(Messages.LinkNote(LinkOutcome.Outdated));
        Assert.Equal("The link was refused on the website.", Messages.LinkNote(LinkOutcome.Denied));
        Assert.Equal("The code ran out. Link again for a new one.", Messages.LinkNote(LinkOutcome.Expired));
        Assert.Equal("Your account has as many launchers linked as it may. Unlink one on Account Settings first.",
                     Messages.LinkNote(LinkOutcome.TooManyLinks));
        Assert.Equal("The server doesn't sync decks just now.", Messages.LinkNote(LinkOutcome.Off));
        Assert.Equal("Too many launchers are linking right now. Try again in a few minutes.", Messages.LinkNote(LinkOutcome.Busy));
        Assert.Equal("Couldn't reach the server. Try again later.", Messages.LinkNote(LinkOutcome.Unreachable));
        Assert.Equal("Couldn't keep the link on this PC. (Disk full)", Messages.Unkept("Disk full"));
    }

    [Fact]
    public void NoMessageHasAnExclamationMark()
    {
        var all = new List<string>
        {
            Messages.NoFolder, Messages.Waiting, Messages.Syncing, Messages.NotOffered, Messages.Unlinked, Messages.UnlinkFailed,
            Messages.Removed(1), Messages.Removed(2),
        };
        foreach (string why in new[] { "unlinked", "password", "bar", "discord", "unused", "operator", "other" })
            all.Add(Messages.Ended(why));
        Assert.All(all, text => Assert.DoesNotContain("!", text));
    }
}
