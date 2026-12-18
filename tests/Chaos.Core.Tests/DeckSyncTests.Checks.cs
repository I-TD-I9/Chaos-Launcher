using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task ManyNewDecksAskForTheGameAFewTimes()
    {
        for (int n = 0; n < 48; n++)
        {
            var deck = FakeSyncServer.Make("extra" + n, 40, (ushort)(0x1000 + n));
            (deck.Born, deck.Rev) = (500 + n, 1);
            zero.Decks.Add(deck);
        }
        int asked = 0;
        await Sync(() =>
        {
            asked++;
            return false;
        }).RunAsync(Saves);
        Assert.Equal(50, Directory.GetFiles(Folder, "*.ydc").Length);
        Assert.True(asked <= 5, asked.ToString());
    }

    [Fact]
    public void ACheckIsAskedAgainAfterAMoment()
    {
        int asked = 0;
        var check = new RecentCheck(() => ++asked > 1, clock);
        Assert.False(check.Ask());
        Assert.False(check.Ask());
        clock.Advance(RecentCheck.Fresh);
        Assert.True(check.Ask());
        Assert.Equal(2, asked);
    }
}
