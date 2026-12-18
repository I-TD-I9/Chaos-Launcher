using System.Text.Json.Nodes;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task ADeckDeletedElsewhereIsRemovedHereWithACopyAndALine()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        zero.Erase("kaiba");
        var report = await RunAsync();
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.True(File.Exists(DeckFile("deck1")));
        Assert.DoesNotContain("kaiba", Record.Decks.Keys);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Assert.Single(Directory.GetDirectories(Backups)), "kaiba.ydc")));
        Assert.Equal(1, Assert.Single(report.Notes, note => note.Kind == SyncNoteKind.Removed).Count);
        Assert.Empty(server.Pushes);
        Assert.Equal(["1 deck deleted elsewhere was removed here."], Messages.Play(report, true, false, new HashSet<string>()));
    }

    [Fact]
    public async Task SeveralDecksDeletedElsewhereAreAllRemovedWithoutAsking()
    {
        ServerHas("joey", 40);
        await RunAsync();
        zero.Erase("kaiba");
        zero.Erase("joey");
        var report = await RunAsync();
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("joey")));
        Assert.Equal(2, Assert.Single(report.Notes, note => note.Kind == SyncNoteKind.Removed).Count);
    }

    [Fact]
    public async Task EveryDeckDeletedElsewhereIsRemovedAndTheFolderStaysWithItsConfig()
    {
        await RunAsync();
        zero.Erase("kaiba");
        zero.Erase("deck1");
        await RunAsync();
        Assert.Empty(Directory.GetFiles(Folder, "*.ydc"));
        Assert.True(File.Exists(Config));
        Assert.Empty(Record.Decks);
    }

    [Fact]
    public async Task ADeckGoneFromARestoredServerIsSentUpAgain()
    {
        await RunAsync();
        byte[] mine = File.ReadAllBytes(DeckFile("kaiba"));
        zero.Decks.Remove(zero.Find("kaiba")!);
        var report = await RunAsync();
        Assert.Equal(mine, File.ReadAllBytes(DeckFile("kaiba")));
        var change = Assert.Single(Changes());
        Assert.Equal(("save", "kaiba", null), ((string)change["op"]!, (string)change["name"]!, (string?)change["base"]));
        Assert.Equal(mine, zero.Find("kaiba")!.File);
        Assert.Equal(zero.Find("kaiba")!.Version, Record.Decks["kaiba"].Version);
        Assert.DoesNotContain(report.Notes, note => note.Kind == SyncNoteKind.Removed);
    }

    [Fact]
    public async Task APcAwayLongerThanTheListKeepsASentUpDeckDeleted()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        var report = await RunAsync();
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.Empty(Changes());
        Assert.Equal(1, Assert.Single(report.Notes, note => note.Kind == SyncNoteKind.Removed).Count);
    }

    [Fact]
    public async Task ALongAwayPcStillRemovesTheDeckAfterACancelledPass()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        server.Wait = (path, cancel) => path == "/api/sync/pull" ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask;
        using var stop = new CancellationTokenSource();
        var run = Sync().RunAsync(Saves, stop.Token);
        await Until(() => server.Routes.Contains("/api/sync/pull"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        server.Wait = null;
        clock.Advance(TimeSpan.FromHours(1));
        await RunAsync();
        Assert.Empty(Changes());
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ALongAwayPcStillRemovesTheDeckAfterAFailedPull()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        server.Wait = (path, _) => path == "/api/sync/pull" ? throw new HttpRequestException() : Task.CompletedTask;
        await RunAsync();
        server.Wait = null;
        clock.Advance(TimeSpan.FromHours(1));
        await RunAsync();
        Assert.Empty(Changes());
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task AGoodPassStartsTheTwentyEightDaysAgain()
    {
        await RunAsync();
        clock.Advance(TimeSpan.FromDays(20));
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(20));
        await RunAsync();
        Assert.Equal(("save", "kaiba"), (Changes().Single()["op"]!.ToString(), Changes().Single()["name"]!.ToString()));
    }

    [Fact]
    public async Task AnAbsentDeletedListLeavesTheDeckAndItsRecordAlone()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        zero.SendDeleted = false;
        for (int pass = 0; pass < 2; pass++)
        {
            await RunAsync();
            Assert.True(File.Exists(DeckFile("kaiba")));
            Assert.Contains("kaiba", Record.Decks.Keys);
            Assert.Empty(server.Pushes);
        }
    }

    [Theory]
    [InlineData("x")]
    [InlineData("[1, \"y\"]")]
    public async Task AnOddDeletedListIsAnAbsentOne(string odd)
    {
        await RunAsync();
        zero.Erase("kaiba");
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
                reply["characters"]![0]!["deleted"] = JsonNode.Parse(odd.StartsWith('[') ? odd : "\"" + odd + "\"");
        };
        await RunAsync();
        Assert.True(File.Exists(DeckFile("kaiba")));
        Assert.Contains("kaiba", Record.Decks.Keys);
    }

    [Fact]
    public async Task ADeckChangedHereIsSentEvenWhenTheServerDeletedIt()
    {
        await RunAsync();
        zero.Erase("kaiba");
        GameSaves("kaiba", 43);
        string mine = HashOf(DeckFile("kaiba"))!;
        await RunAsync();
        Assert.Equal(mine, HashOf(DeckFile("kaiba")));
        Assert.Equal(mine, HashOf(zero.Find("kaiba")!));
    }

    [Fact]
    public async Task TwoDecksDeletedByHandAreDeletedOnTheServerWithoutAsking()
    {
        ServerHas("joey", 40);
        await RunAsync();
        byte[] kaiba = zero.Find("kaiba")!.File;
        File.Delete(DeckFile("kaiba"));
        File.Delete(DeckFile("joey"));
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
        Assert.Null(zero.Find("joey"));
        Assert.NotNull(zero.Find("deck1"));
        Assert.Equal(2, zero.Trash.Count);
        Assert.Equal(2, Changes().Count(change => (string)change["op"]! == "delete"));
        Assert.Equal(kaiba, File.ReadAllBytes(Path.Combine(Assert.Single(Directory.GetDirectories(Backups)), "kaiba.ydc")));
        Assert.Equal(["deck1"], Record.Decks.Keys);
    }

    [Fact]
    public async Task EveryDeckDeletedByHandComesBackOnce()
    {
        await RunAsync();
        File.Delete(DeckFile("deck1"));
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        Assert.Equal(zero.Find("deck1")!.File, File.ReadAllBytes(DeckFile("deck1")));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.Empty(zero.Trash);
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
    }

    [Fact]
    public async Task AnUnreadableDeckFileStillMeansTheFolderHasDecks()
    {
        await RunAsync();
        File.Delete(DeckFile("deck1"));
        File.Delete(DeckFile("kaiba"));
        File.WriteAllBytes(DeckFile("junk"), [1, 2, 3]);
        await RunAsync();
        Assert.Null(zero.Find("deck1"));
        Assert.Null(zero.Find("kaiba"));
    }
}
