using System.Net;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    void NotKnownYet() => new SyncRecord().Save(Launcher);

    [Fact]
    public async Task APassWithNoKnownLoginAsksTheLoginFirstAndGoesOnWhenLinked()
    {
        NotKnownYet();
        GameSaves("joey", 40);
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(["/api/sync/login"], server.Asked);
        Assert.Equal(["Zero"], SyncRecord.Load(Launcher).Names);
        Assert.NotNull(zero.Find("joey"));
    }

    [Fact]
    public async Task OnceKnownTheLoginIsNotAskedAgain()
    {
        NotKnownYet();
        await RunAsync();
        await RunAsync();
        Assert.Single(server.Asked);
    }

    [Theory]
    [InlineData("waiting")]
    [InlineData("none")]
    public async Task AWaitingOrMissingLoginTouchesNothing(string word)
    {
        NotKnownYet();
        server.LoginWord = word;
        GameSaves("joey", 40);
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.NotLinked, report.Outcome);
        Assert.Empty(server.Routes);
        Assert.Null(SyncRecord.Load(Launcher).Names);
        Assert.Null(zero.Find("joey"));
        Assert.True(File.Exists(DeckFile("joey")));
        Assert.False(Directory.Exists(Path.Combine(Launcher, DeckSync.BackupsFolder)));
    }

    [Fact]
    public async Task ALoginTheServerEndedForgetsTheSecret()
    {
        NotKnownYet();
        server.Answer = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""");
        Assert.Equal(SyncOutcome.Ended, (await RunAsync()).Outcome);
        Assert.Null(LinkToken.Read(Launcher));
        Assert.Empty(server.Routes);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 60}""", SyncOutcome.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "server_busy"}""", SyncOutcome.Busy)]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncOutcome.Off)]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""", SyncOutcome.Outdated)]
    public async Task ALoginTheServerRefusedKeepsTheSecretAndTouchesNothing(HttpStatusCode status, string body, SyncOutcome outcome)
    {
        NotKnownYet();
        server.Answer = (status, body);
        Assert.Equal(outcome, (await RunAsync()).Outcome);
        Assert.NotNull(LinkToken.Read(Launcher));
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task TheFirstSyncAtAStartPassAsksNothingAndKeepsEveryDeck()
    {
        GameSaves("joey", 40);
        byte[] mine = File.ReadAllBytes(DeckFile("joey"));
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(mine, File.ReadAllBytes(DeckFile("joey")));
        Assert.Equal(HashOf(DeckFile("joey")), HashOf(zero.Find("joey")!));
        Assert.Equal(zero.Find("deck1")!.File, File.ReadAllBytes(DeckFile("deck1")));
        string copy = Assert.Single(Directory.GetDirectories(Backups));
        Assert.True(File.Exists(Path.Combine(copy, "joey.ydc")));
    }

    [Fact]
    public async Task AFullTrashRefusesTheDeleteAndTheDeckIsKeptAndTold()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        server.DeleteRefusal = "trash_full";
        var report = await RunAsync();
        Assert.NotNull(zero.Find("kaiba"));
        Assert.True(Record.Decks.ContainsKey("kaiba"));
        Assert.Contains(report.Notes, note => note is { Kind: SyncNoteKind.Refused, Name: "kaiba" });
        Assert.Single(Directory.GetDirectories(Backups));
        server.DeleteRefusal = null;
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
    }

    [Fact]
    public async Task TheRecordAndItsLinesSurviveARestart()
    {
        await RunAsync();
        var sync = Sync();
        Assert.True(sync.Edit(record => record.Lines = ["One deck was added."]));
        var again = Sync();
        Assert.Equal(["One deck was added."], again.KeptLines());
        Assert.Equal(["Zero"], SyncRecord.Load(Launcher).Names);
    }

    [Fact]
    public async Task APlayPassLineStaysThroughTheExitPassThatSaysNothing()
    {
        await RunAsync();
        var sync = Sync();
        var shown = sync.KeepLines(Messages.Play(new SyncReport(SyncOutcome.TimedOut), true, false, new HashSet<string>()));
        Assert.Single(shown);
        var exit = sync.KeepLines(Messages.Play(new SyncReport(SyncOutcome.RateLimited), false, false, new HashSet<string>()));
        Assert.Equal(shown, exit);
        Assert.Equal(shown, Sync().KeptLines());
    }
}
