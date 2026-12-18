using System.Net;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 2000 && !done(); i++)
            await Task.Delay(5);
        Assert.True(done());
    }

    [Fact]
    public async Task AnOlderFolderPutBackAfterALostAnswerIsNotTakenForTheSentDeck()
    {
        await RunAsync();
        GameSaves("kaiba", 44);
        string sent = HashOf(DeckFile("kaiba"))!;
        server.LoseReply = true;
        await RunAsync();
        GameSaves("kaiba", 3, 0x900);
        string old = HashOf(DeckFile("kaiba"))!;
        File.SetLastWriteTimeUtc(DeckFile("kaiba"), DateTime.UtcNow.AddDays(-9));
        await RunAsync();
        Assert.Equal(sent, HashOf(zero.Find("kaiba")!));
        Assert.Contains(zero.Decks, stored => HashOf(stored) == old);
    }

    [Fact]
    public async Task TwoDecksOfOneNameInAPullAreNoCrash()
    {
        await RunAsync();
        ServerSaves("deck1", 41);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/pull")
                reply["decks"]!.AsArray().Add(reply["decks"]![0]!.DeepClone());
        };
        var report = await RunAsync();
        Assert.NotEqual(SyncOutcome.Done, report.Outcome);
        Assert.Equal(40, YdcFile.Decode(File.ReadAllBytes(DeckFile("deck1")), out _)!.Main.Length);
    }

    [Fact]
    public async Task TwoDecksOfOneNameInTheStateLeaveTheCharacterAlone()
    {
        await RunAsync();
        GameSaves("deck1", 41);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
                reply["characters"]![0]!["decks"]!.AsArray().Add(reply["characters"]![0]!["decks"]![0]!.DeepClone());
        };
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Empty(server.Pushes);
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
    }

    [Fact]
    public async Task ATextWithHalfASurrogatePairIsAnUnreadableReply()
    {
        server.Answer = (HttpStatusCode.OK, """{"ok": true, "characters": [{"id": 1, "name_hex": "\ud800", "folder_ok": true, "active": null, "decks": []}]}""");
        var report = await RunAsync();
        Assert.NotEqual(SyncOutcome.Done, report.Outcome);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task AStateThatLeavesADeckOutDeletesNothingWhenThePullHasIt()
    {
        await RunAsync();
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
            {
                var decks = reply["characters"]![0]!["decks"]!.AsArray();
                decks.Remove(decks.Single(deck => (string)deck!["name"]! == "kaiba"));
            }
        };
        await RunAsync();
        Assert.True(File.Exists(DeckFile("kaiba")));
        Assert.Contains("kaiba", Record.Decks.Keys);
    }

    [Fact]
    public async Task AStateThatLeavesAMissingDeckOutDropsNothingWhenThePullHasIt()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
            {
                var decks = reply["characters"]![0]!["decks"]!.AsArray();
                decks.Remove(decks.Single(deck => (string)deck!["name"]! == "kaiba"));
            }
        };
        await RunAsync();
        Assert.Contains("kaiba", Record.Decks.Keys);
        Assert.NotNull(zero.Find("kaiba"));
    }

    [Fact]
    public async Task ALostAnswerThenAWebsiteEditThenASecondEditKeepsBoth()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        server.LoseReply = true;
        await RunAsync();
        ServerSaves("kaiba", 45);
        string web = HashOf(zero.Find("kaiba")!);
        GameSaves("kaiba", 43);
        string second = HashOf(DeckFile("kaiba"))!;
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Equal(web, HashOf(zero.Find("kaiba")!));
        Assert.Contains(zero.Decks, stored => HashOf(stored) == second);
    }

    [Fact]
    public async Task ASecondPassWhileOneIsHungFindsTheLockTaken()
    {
        server.Wait = (_, cancel) => Task.Delay(Timeout.Infinite, cancel);
        using var stop = new CancellationTokenSource();
        var first = Sync().RunAsync(Saves, stop.Token);
        await Until(() => server.Routes.Count == 1);
        string lockFile = new SyncApi(new HttpClient(server), Api, clock).Files.Lock;
        Assert.Equal(LockState.Busy, SyncLock.Take(Launcher, lockFile, Path.GetFullPath(Saves), out var taken));
        Assert.Null(taken);
        Assert.Equal(SyncOutcome.Locked, (await Sync().RunAsync(Saves)).Outcome);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    [Fact]
    public async Task APushInFlightIsInTheRecordAndStaysThereAfterACancel()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        string hash = HashOf(DeckFile("kaiba"))!;
        string? inFlight = null;
        server.Wait = (path, cancel) =>
        {
            if (path != "/api/sync/push")
                return Task.CompletedTask;
            inFlight = Record.Decks["kaiba"].Sent;
            return Task.Delay(Timeout.Infinite, cancel);
        };
        using var stop = new CancellationTokenSource();
        var run = Sync().RunAsync(Saves, stop.Token);
        await Until(() => inFlight is not null);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(hash, inFlight);
        Assert.Equal(hash, Record.Decks["kaiba"].Sent);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task ADamagedDeckWithTheServerUnchangedIsNotDeleted(int length)
    {
        await RunAsync();
        File.WriteAllBytes(DeckFile("kaiba"), new byte[length]);
        var report = await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Contains(report.Notes, note => note is { Kind: SyncNoteKind.Damaged, Name: "kaiba" });
        Assert.NotNull(zero.Find("kaiba"));
        Assert.Contains("kaiba", Record.Decks.Keys);
    }

    [Fact]
    public async Task ACancelKeepsWhatThePassHadBound()
    {
        server.Wait = (path, cancel) => path == "/api/sync/pull" ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask;
        using var stop = new CancellationTokenSource();
        var run = Sync().RunAsync(Saves, stop.Token);
        await Until(() => server.Routes.Contains("/api/sync/pull"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal("Zero", Record.Folder);
    }
}
