using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    int served = 700;

    FakeSyncServer.Deck ServerHas(string name, int main, ushort first = 0x900)
    {
        var deck = FakeSyncServer.Make(name, main, first);
        (deck.Born, deck.Rev) = (++served, 1);
        zero.Decks.Add(deck);
        return deck;
    }

    int ActiveChanges() => Changes().Count(change => (string)change["op"]! == "active");

    byte[] ConfigText(string name) => System.Text.Encoding.ASCII.GetBytes(name + "\r\n");

    [Fact]
    public async Task WebSetsActiveWhileGameRunsIsNotOverridden()
    {
        ServerHas("joey", 40);
        await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        zero.Active = "joey";
        await Sync(() => true).RunAsync(Saves);
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Equal("joey", Record.BaseActive);
        Assert.Equal("deck1", Record.ConfigSeen);
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal("joey", zero.Active);
        Assert.Equal(ConfigText("joey"), File.ReadAllBytes(Config));
        Assert.Equal("joey", Record.ConfigSeen);
    }

    [Fact]
    public async Task CancelledPassDoesNotPushTheOldName()
    {
        ServerHas("joey", 40);
        await RunAsync();
        zero.Active = "joey";
        using var stop = new CancellationTokenSource();
        server.Tamper = (path, _) =>
        {
            if (path == "/api/sync/pull")
                stop.Cancel();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sync().RunAsync(Saves, stop.Token));
        server.Tamper = null;
        Assert.Equal("deck1", Record.BaseActive);
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal("joey", zero.Active);
        Assert.Equal(ConfigText("joey"), File.ReadAllBytes(Config));
    }

    [Fact]
    public async Task ConflictAnswerDoesNotRepush()
    {
        ServerHas("joey", 40);
        ServerHas("jaden", 40, 0xA00);
        await RunAsync();
        zero.Active = "jaden";
        File.WriteAllBytes(Config, ConfigText("joey"));
        await RunAsync();
        Assert.Equal(ConfigText("jaden"), File.ReadAllBytes(Config));
        Assert.Equal(1, ActiveChanges());
        await RunAsync();
        await RunAsync();
        Assert.Equal(1, ActiveChanges());
        Assert.Equal("jaden", zero.Active);
        Assert.Equal("jaden", Record.ConfigSeen);
    }

    [Fact]
    public async Task PickAfterDeletingTheActiveDeckReachesTheServer()
    {
        ServerHas("joey", 40);
        await RunAsync();
        File.Delete(DeckFile("deck1"));
        File.WriteAllBytes(Config, ConfigText("joey"));
        await RunAsync();
        Assert.Null(zero.Find("deck1"));
        Assert.Equal("joey", zero.Active);
        Assert.Equal(ConfigText("joey"), File.ReadAllBytes(Config));
        await RunAsync();
        Assert.Equal(1, ActiveChanges());
    }

    [Fact]
    public async Task NewPcTimedOutFallbackDoesNotReplaceServerActive()
    {
        ServerHas("joey", 40);
        zero.Active = "joey";
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Config, ConfigText("deck1"));
        await Sync(() => true).RunAsync(Saves);
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Equal("deck1", Record.ConfigSeen);
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal("joey", zero.Active);
        Assert.Equal(ConfigText("joey"), File.ReadAllBytes(Config));
    }

    [Fact]
    public async Task ConfigSeenNullAtFirstSyncWithNoServerActivePushesNext()
    {
        zero.Active = null;
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(DeckFile("deck1"), zero.Find("deck1")!.File);
        File.WriteAllBytes(Config, ConfigText("deck1"));
        await RunAsync();
        Assert.Null(Record.ConfigSeen);
        Assert.Equal(0, ActiveChanges());
        await RunAsync();
        Assert.Equal("deck1", zero.Active);
        Assert.Equal("deck1", Record.ConfigSeen);
        Assert.Equal(1, ActiveChanges());
    }

    [Fact]
    public async Task TheFirstSyncLeavesTheChosenDeckWhenItIsHere()
    {
        ServerHas("joey", 40);
        zero.Active = "joey";
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(DeckFile("deck1"), zero.Find("deck1")!.File);
        File.WriteAllBytes(Config, ConfigText("deck1"));
        await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.True(File.Exists(DeckFile("joey")));
        await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Equal("deck1", zero.Active);
        await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Equal("deck1", zero.Active);
        Assert.Equal(1, ActiveChanges());
    }

    [Fact]
    public async Task AConfigBackupThatFailsHasNoDeckLine()
    {
        ServerHas("joey", 40);
        await RunAsync();
        zero.Active = "joey";
        Directory.CreateDirectory(Path.GetDirectoryName(Backups)!);
        File.WriteAllText(Backups, "not a folder");
        var report = await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Empty(report.Notes);
    }

    [Fact]
    public async Task ARecordFrom093TakesTheFileAsSeen()
    {
        ServerHas("joey", 40);
        await RunAsync();
        var old = SyncRecord.Load(Launcher);
        old.Characters["100123"].ConfigSeen = null;
        old.Characters["100123"].Bound = null;
        old.Save(Launcher);
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal("deck1", Record.ConfigSeen);
        Assert.True(Record.Bound);
    }

    [Fact]
    public async Task ActiveRefusedAsNotFoundIsAskedAgainAtPlayOnly()
    {
        ServerHas("joey", 40);
        await RunAsync();
        zero.Erase("joey");
        File.WriteAllBytes(Config, ConfigText("joey"));
        await RunAsync();
        Assert.Equal(1, ActiveChanges());
        Assert.Equal("joey|deck1", Record.Held[Outcomes.ActiveKey]);
        await Sync().RunAsync(Saves, default, play: false);
        Assert.Equal(1, ActiveChanges());
        await RunAsync();
        Assert.Equal(2, ActiveChanges());
    }
}
