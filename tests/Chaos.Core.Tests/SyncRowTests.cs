using Chaos.Sync;

namespace Chaos.Tests;

public sealed class SyncRowTests
{
    static SyncRow Row(bool? offered = true, bool syncing = false, bool failed = false,
                       IReadOnlyList<string>? names = null) =>
        SyncRow.From(new SyncRowState(offered, syncing, failed, names));

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void ThereIsNoCardWhenTheServerDoesNotOfferIt(bool? offered)
    {
        Assert.False(Row(offered).Shown);
        Assert.False(Row(offered, names: ["Zero"]).Shown);
    }

    [Fact]
    public void ASyncingPassShowsItsWord()
    {
        Assert.Equal("Syncing decks\u2026", Row(syncing: true, failed: true, names: ["Zero"]).Value);
        Assert.Equal("Syncing decks\u2026", Row(syncing: true).Value);
    }

    [Fact]
    public void AFailedPassOfAKnownPcSaysSo()
    {
        var row = Row(failed: true, names: ["Zero"]);
        Assert.Equal((true, "Couldn't sync. Will try again."), (row.Shown, row.Value));
    }

    [Fact]
    public void ARowIsShownWheneverTheServerOffersIt()
    {
        Assert.True(Row().Shown);
        Assert.True(Row(syncing: true).Shown);
        Assert.True(Row(names: []).Shown);
    }

    [Fact]
    public void ANewPcWaitsForTheLogin()
    {
        Assert.Equal("Starts the next time you log in to the game", Row().Value);
        Assert.Equal("Starts the next time you log in to the game", Row(failed: true).Value);
    }

    [Fact]
    public void SyncedNamesTheCharactersNeverTheAccount()
    {
        Assert.Equal("Synced: Zero, Kaiba", Row(names: ["Zero", "Kaiba"]).Value);
        Assert.Equal("Synced: Zero", Row(names: ["Zero"]).Value);
        Assert.Equal("Synced", Row(names: []).Value);
    }

    // A second player, who played without a ticket, reads the characters the launcher syncs.
    [Fact]
    public void AnotherPlayerWithoutATicketReadsTheLaunchersCharacters()
    {
        var row = Row(names: ["Alpha", "Beta"]);
        Assert.Equal("Synced: Alpha, Beta", row.Value);
        Assert.DoesNotContain("Gamma", row.Value);
    }

    [Theory]
    [InlineData(SyncOutcome.Unreachable, true)]
    [InlineData(SyncOutcome.Busy, true)]
    [InlineData(SyncOutcome.RateLimited, true)]
    [InlineData(SyncOutcome.TimedOut, true)]
    [InlineData(SyncOutcome.Unwritable, true)]
    [InlineData(SyncOutcome.NoFolder, true)]
    [InlineData(SyncOutcome.Done, false)]
    [InlineData(SyncOutcome.Locked, false)]
    [InlineData(SyncOutcome.Running, false)]
    [InlineData(SyncOutcome.Cancelled, false)]
    [InlineData(SyncOutcome.NotLinked, false)]
    [InlineData(SyncOutcome.Ended, false)]
    [InlineData(SyncOutcome.Outdated, false)]
    [InlineData(SyncOutcome.Off, false)]
    public void OnlyARealFailureIsAFailure(SyncOutcome outcome, bool failure) => Assert.Equal(failure, SyncRow.Failure(outcome));
}
