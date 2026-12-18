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
            Assert.Equal("Your decks are being synced by another launcher window right now. They'll sync next time.", Assert.Single(Play(Report(SyncOutcome.Locked), play)));
    }

    [Fact]
    public void M6SaysSomewhereElse()
    {
        string line = Assert.Single(Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.KeptBoth, "deck1", Text: "deck1~2"))));
        Assert.Equal("\u201cdeck1\u201d differed from the one on the server. Both are kept, and yours is \u201cdeck1~2\u201d.", line);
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
        Assert.Equal("Couldn't keep a copy of \u201ckaiba\u201d, so it wasn't removed or replaced.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.BackupFailed, "kaiba")))[0]);
        Assert.Equal("\u201ckaiba\u201d couldn't be read, so it wasn't synced.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Damaged, "kaiba")))[0]);
        Assert.Equal("1 deck on this PC wasn't synced and stays only here.",
                     Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.LeftOut, Count: 1)))[0]);
        Assert.Equal("4 decks on this PC weren't synced and stay only here.",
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
        Assert.StartsWith("\u201ck\u201d differed from", lines[0]);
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
    [InlineData(SyncOutcome.TimedOut, "Syncing took too long, so the game uses the decks on this PC.")]
    [InlineData(SyncOutcome.Unreachable, "Couldn't sync your decks. Your other PCs and the website get your changes next time.")]
    [InlineData(SyncOutcome.Busy, "Couldn't sync your decks. Your other PCs and the website get your changes next time.")]
    [InlineData(SyncOutcome.Outdated, "This launcher is too old to sync decks. Update it.")]
    public void TheFailuresAreTheSpecs(SyncOutcome outcome, string text) => Assert.Equal(text, Assert.Single(Play(Report(outcome))));

    [Fact]
    public void APassThatPlayCancelledSaysNothing() => Assert.Empty(Play(Report(SyncOutcome.Cancelled)));

    static readonly SyncOutcome[] Outcomes = Enum.GetValues<SyncOutcome>();

    static IEnumerable<string> EveryText()
    {
        var all = new List<string>
        {
            Messages.NoFolder, Messages.Syncing, Messages.Arrived, Messages.Removed(1), Messages.Removed(2),
            SyncRow.Off, SyncRow.TurnOn, SyncRow.TurnOff, SyncRow.FailedText, SyncRow.NotYet,
        };
        var notes = Enum.GetValues<SyncNoteKind>().Select(kind => new SyncNote(kind, "deck1", 2, "text")).ToArray();
        foreach (var outcome in Outcomes)
            foreach (bool play in new[] { true, false })
                all.AddRange(Messages.Play(new SyncReport(outcome) { Notes = notes }, play, unwritten: false, new HashSet<string>()));
        foreach (var names in new IReadOnlyList<string>?[] { null, [], ["Zero"], ["Zero", "Kaiba"] })
            foreach (bool failed in new[] { false, true })
                all.Add(SyncRow.From(new SyncRowState(true, true, false, failed, names, false)).Value);
        return all;
    }

    [Fact]
    public void NoTextHasAnExclamationMarkOrADash()
    {
        Assert.All(EveryText(), text =>
        {
            Assert.DoesNotContain("!", text);
            Assert.DoesNotContain("\u2014", text);
        });
    }

    [Fact]
    public void NoTextAPlayerReadsSaysLinkOrDiscord()
    {
        Assert.All(EveryText(), text =>
        {
            Assert.DoesNotContain("link", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("discord", text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData(SyncOutcome.Ended)]
    [InlineData(SyncOutcome.NotLinked)]
    [InlineData(SyncOutcome.Done)]
    [InlineData(SyncOutcome.Off)]
    [InlineData(SyncOutcome.Cancelled)]
    [InlineData(SyncOutcome.Running)]
    public void ASecretThatEndedOrWasNeverMadeSaysNothing(SyncOutcome outcome)
    {
        Assert.Empty(Play(Report(outcome)));
        Assert.Empty(Play(Report(outcome), play: false));
    }

    [Fact]
    public void ArrivedIsTheOneLineOfTheNewPc()
    {
        Assert.Equal(["Your decks are here now. Press Play again."], Play(Report(SyncOutcome.Done, new SyncNote(SyncNoteKind.Arrived)), play: false));
    }

    [Fact]
    public void LinesNotSeenStayUnderTheNewOnes()
    {
        Assert.Equal(["a", "b"], Messages.Merge([], ["a", "b"]));
        Assert.Equal(["n", "a", "b"], Messages.Merge(["n"], ["a", "b"]));
        Assert.Equal(["n", "a"], Messages.Merge(["n"], ["a", "n"]));
        Assert.Equal(["n", "a", "and 2 more."], Messages.Merge(["n"], ["a", "b", "c"]));
        Assert.Equal(["n", "a"], Messages.Merge(["n"], ["a", "and 4 more."]));
        Assert.Equal(["x", "y", "and 3 more."], Messages.Merge(["x", "y", "and 3 more."], ["a"]));
    }
}
