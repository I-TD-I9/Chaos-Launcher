using System.Text.Json.Nodes;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task LostAnswerThenSecondEditIsNotAConflict()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        string first = HashOf(DeckFile("kaiba"))!;
        server.LoseReply = true;
        Assert.Equal(SyncOutcome.Unreachable, (await RunAsync()).Outcome);
        Assert.Equal(first, Record.Decks["kaiba"].Sent);
        Assert.Equal(first, HashOf(zero.Find("kaiba")!));
        GameSaves("kaiba", 43);
        string second = HashOf(DeckFile("kaiba"))!;
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Null(zero.Find("kaiba~2"));
        Assert.Equal(second, HashOf(zero.Find("kaiba")!));
        Assert.Equal(second, HashOf(DeckFile("kaiba")));
        Assert.Null(Record.Decks["kaiba"].Sent);
        Assert.Equal(zero.Find("kaiba")!.Version, Record.Decks["kaiba"].Version);
    }

    [Fact]
    public async Task LostAnswerWithSentPullsAndAdoptsVersion()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        string saved = HashOf(DeckFile("kaiba"))!;
        server.LoseReply = true;
        await RunAsync();
        server.Routes.Clear();
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Single(server.Pushes);
        Assert.Equal(["/api/sync/state", "/api/sync/pull"], server.Routes);
        var kept = Record.Decks["kaiba"];
        Assert.Equal((zero.Find("kaiba")!.Version, saved), (kept.Version, kept.Hash));
        Assert.Null(kept.Sent);
    }

    [Fact]
    public async Task LostAnswerThatTheServerNeverTookIsPushedAgain()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        server.Answer = (System.Net.HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "busy"}""");
        Assert.Equal(SyncOutcome.Busy, (await Sync().RunAsync(Saves)).Outcome);
        server.Answer = null;
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Equal(HashOf(DeckFile("kaiba")), HashOf(zero.Find("kaiba")!));
        Assert.Null(Record.Decks["kaiba"].Sent);
        Assert.Null(zero.Find("kaiba~2"));
    }

    [Fact]
    public async Task ResultCountMismatchRecordsNothing()
    {
        await RunAsync();
        string version = Record.Decks["kaiba"].Version;
        GameSaves("kaiba", 42);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/push")
                reply["results"]!.AsArray().Clear();
        };
        Assert.Equal(SyncOutcome.Unreachable, (await RunAsync()).Outcome);
        server.Tamper = null;
        Assert.Equal(version, Record.Decks["kaiba"].Version);
        Assert.NotNull(Record.Decks["kaiba"].Sent);
        await RunAsync();
        Assert.Single(server.Pushes);
        Assert.Equal(zero.Find("kaiba")!.Version, Record.Decks["kaiba"].Version);
    }

    [Fact]
    public async Task AnAnswerForAnotherChangeIsNotApplied()
    {
        await RunAsync();
        GameSaves("kaiba", 42);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/push")
                reply["results"]![0]!["op"] = "delete";
        };
        Assert.Equal(SyncOutcome.Unreachable, (await RunAsync()).Outcome);
        Assert.Contains("kaiba", Record.Decks.Keys);
    }

    [Fact]
    public async Task HeldDeckIsTriedAtPlayOnly()
    {
        for (int n = 0; n < 48; n++)
            ServerHas("s" + n, 1, (ushort)(0xB00 + n));
        await RunAsync();
        GameSaves("fresh", 40);
        var refused = await RunAsync();
        Assert.Contains(refused.Notes, note => note.Kind == SyncNoteKind.Refused && note.Name == "fresh");
        Assert.Equal(HashOf(DeckFile("fresh")), Record.Held["fresh"]);
        Assert.Empty(Record.Refused);
        Assert.Single(server.Pushes);
        await Sync().RunAsync(Saves, default, play: false);
        Assert.Single(server.Pushes);
        await RunAsync();
        Assert.Equal(2, server.Pushes.Count);
        GameSaves("fresh", 41);
        await Sync().RunAsync(Saves, default, play: false);
        Assert.Equal(3, server.Pushes.Count);
    }

    [Fact]
    public async Task RefusedDeckForGoodNeverComesBackUntilItChanges()
    {
        await RunAsync();
        GameSaves("bad", 40);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/push")
                reply["results"] = new JsonArray(new JsonObject
                {
                    ["op"] = "save", ["name"] = "bad", ["outcome"] = "refused", ["error"] = "ydc_unknown_card", ["message"] = "A card is not known.",
                });
        };
        await RunAsync();
        server.Tamper = null;
        Assert.Equal(HashOf(DeckFile("bad")), Record.Refused["bad"]);
        await RunAsync();
        await Sync().RunAsync(Saves, default, play: false);
        Assert.Single(server.Pushes);
    }

    [Fact]
    public async Task ARecordedDeckTheServerNoLongerHasIsDroppedWhenItIsNotThereToo()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        zero.Erase("kaiba");
        await RunAsync();
        Assert.DoesNotContain("kaiba", Record.Decks.Keys);
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task ACopyMadeByTheServerArrivesInTheSamePass()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        string game = HashOf(DeckFile("kaiba"))!;
        await RunAsync();
        Assert.Equal(game, HashOf(DeckFile("kaiba~2")));
        Assert.Equal(game, HashOf(zero.Find("kaiba~2")!));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ALocalFileWithTheCopysNameKeepsItsContent()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        GameSaves("kaiba~2", 44, 0x600);
        string mine = HashOf(DeckFile("kaiba~2"))!;
        await RunAsync();
        await RunAsync();
        Assert.Contains(zero.Decks, stored => HashOf(stored) == mine);
        Assert.Contains(Directory.GetFiles(Folder, "*.ydc"), file => HashOf(file) == mine);
    }
}
