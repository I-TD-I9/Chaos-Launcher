using System.Net;
using System.Text;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class SyncTimingTests : IDisposable
{
    static readonly Uri Api = ServerEndpoints.Public.Api;
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-synctime-" + Guid.NewGuid().ToString("N"));
    readonly FakeSyncServer server = new();
    readonly ManualClock clock = new();
    readonly FakeSyncServer.Character zero;

    public SyncTimingTests()
    {
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        zero = server.Add(100123, "Zero", FakeSyncServer.Make("deck1", 40));
        zero.Active = "deck1";
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    string Launcher => Path.Combine(root, "launcher");
    string Saves => Path.Combine(root, "saves");
    string Folder => Path.Combine(Saves, "profiles", "Zero");

    SyncApi Api_() => new(new HttpClient(server), Api, clock);

    SyncSchedule Schedule() => new(new DeckSync(Api_(), Launcher, clock), clock);

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 2000 && !done(); i++)
            await Task.Delay(5);
        Assert.True(done());
    }

    void Hang() => server.Wait = (_, cancel) => Task.Delay(Timeout.Infinite, cancel);

    [Fact]
    public async Task PlayWaitsAtMostTheLimit()
    {
        Hang();
        var schedule = Schedule();
        var play = schedule.BeforePlayAsync(Saves);
        await Until(() => server.Routes.Count == 1);
        clock.Advance(SyncSchedule.PlayLimit - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.False(play.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        var report = await play;
        Assert.Equal(SyncOutcome.TimedOut, report.Outcome);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task PlaySyncsFirstWhenTheServerAnswers()
    {
        var report = await Schedule().BeforePlayAsync(Saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.True(File.Exists(Path.Combine(Folder, "deck1.ydc")));
        Assert.Equal("deck1\r\n", File.ReadAllText(Path.Combine(Folder, "config.txt")));
    }

    [Fact]
    public async Task PlayStopsTheStartSyncAndStillKeepsToTheLimit()
    {
        Hang();
        var schedule = Schedule();
        var atStart = schedule.AtStartAsync(Saves, gameRunning: false);
        await Until(() => server.Routes.Count == 1);
        var play = schedule.BeforePlayAsync(Saves);
        Assert.Equal(SyncOutcome.Cancelled, (await atStart).Outcome);
        await Until(() => server.Routes.Count == 2);
        clock.Advance(SyncSchedule.PlayLimit);
        Assert.Equal(SyncOutcome.TimedOut, (await play).Outcome);
    }

    [Fact]
    public async Task NothingAtStartWhileTheGameRuns()
    {
        var report = await Schedule().AtStartAsync(Saves, gameRunning: true);
        Assert.Equal(SyncOutcome.Running, report.Outcome);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task NoWritesWhileRunning()
    {
        var schedule = Schedule();
        await schedule.BeforePlayAsync(Saves);
        schedule.GameStarted();
        server.Routes.Clear();
        zero.Find("deck1")!.Main = [.. Enumerable.Range(0x600, 41).Select(n => (ushort)n)];
        zero.Find("deck1")!.Rev++;
        byte[] before = File.ReadAllBytes(Path.Combine(Folder, "deck1.ydc"));
        Assert.Equal(SyncOutcome.Running, (await schedule.AtStartAsync(Saves, gameRunning: false)).Outcome);
        Assert.Equal(SyncOutcome.Running, (await schedule.BeforePlayAsync(Saves)).Outcome);
        Assert.Empty(server.Routes);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Folder, "deck1.ydc")));
        Assert.True(schedule.GameRunning);
    }

    [Fact]
    public async Task GameStartStopsASyncInFlight()
    {
        var schedule = Schedule();
        Hang();
        var atStart = schedule.AtStartAsync(Saves, gameRunning: false);
        await Until(() => server.Routes.Count == 1);
        schedule.GameStarted();
        Assert.Equal(SyncOutcome.Cancelled, (await atStart).Outcome);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task ExitWithAnotherClientOpenSyncsNothing()
    {
        var schedule = Schedule();
        await schedule.BeforePlayAsync(Saves);
        schedule.GameStarted();
        server.Routes.Clear();
        File.WriteAllBytes(Path.Combine(Folder, "joey.ydc"),
                          YdcFile.Encode(new YdcDeck([.. Enumerable.Range(0x500, 40).Select(n => (ushort)n)], [], [])));
        var report = await schedule.AfterExitAsync(Saves, anotherRunning: true);
        Assert.Equal(SyncOutcome.Running, report.Outcome);
        Assert.False(schedule.GameRunning);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task ExitPushesWhatTheGameSaved()
    {
        var schedule = Schedule();
        await schedule.BeforePlayAsync(Saves);
        schedule.GameStarted();
        File.WriteAllBytes(Path.Combine(Folder, "joey.ydc"),
                          YdcFile.Encode(new YdcDeck([.. Enumerable.Range(0x500, 40).Select(n => (ushort)n)], [], [])));
        var report = await schedule.AfterExitAsync(Saves);
        Assert.False(schedule.GameRunning);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(1, report.Sent);
        Assert.NotNull(zero.Find("joey"));
        Assert.Equal("/api/sync/push", server.Routes[^1]);
    }
}
