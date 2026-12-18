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

    sealed class LinkServer : HttpMessageHandler
    {
        public Queue<(HttpStatusCode, string)> Polls { get; } = new();
        public List<string> Seen { get; } = [];
        public (HttpStatusCode, string) Unlink { get; set; } = (HttpStatusCode.OK, """{"ok": true}""");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string path = request.RequestUri!.AbsolutePath;
            lock (Seen)
                Seen.Add(path);
            var (status, body) = path switch
            {
                "/api/launcher/start" => (HttpStatusCode.OK, """
                    {"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 600, "interval": 5,
                     "verify_url": "https://chaos-rebirth.com/account/?next=%2Faccount%2Fsettings%2F"}
                    """),
                "/api/launcher/poll" => Polls.Count > 0 ? Polls.Dequeue() : (HttpStatusCode.OK, """{"ok": true, "state": "pending", "interval": 5}"""),
                "/api/sync/unlink" => Unlink,
                _ => (HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}"""),
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    int Polls(LinkServer link)
    {
        lock (link.Seen)
            return link.Seen.Count(path => path == "/api/launcher/poll");
    }

    [Fact]
    public async Task LinkPollsAtTheIntervalAndKeepsTheToken()
    {
        LinkToken.Forget(Launcher);
        var link = new LinkServer();
        link.Polls.Enqueue((HttpStatusCode.OK, """{"ok": true, "state": "pending", "interval": 5}"""));
        link.Polls.Enqueue((HttpStatusCode.TooManyRequests, """{"ok": false, "error": "slow_down", "retry_after": 5}"""));
        link.Polls.Enqueue((HttpStatusCode.OK, """
            {"ok": true, "state": "linked", "token": "newtoken_0123456789", "link": {"id": 3, "label": "Chaos Launcher"}}
            """));
        LinkGrant? shown = null;
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        var linking = flow.RunAsync(grant => shown = grant);
        await Until(() => clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        Assert.Equal("BCDF-GHJK", shown!.UserCode);
        clock.Advance(TimeSpan.FromSeconds(5));
        await Until(() => Polls(link) == 1 && clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        await Until(() => Polls(link) == 2 && clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(2, Polls(link));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(LinkOutcome.Linked, await linking);
        Assert.Equal("newtoken_0123456789", LinkToken.Read(Launcher));
        Assert.Equal("Chaos Launcher", SyncRecord.Load(Launcher).Label);
        Assert.DoesNotContain("newtoken", File.ReadAllText(Path.Combine(Launcher, SyncRecord.FileName)));
    }

    [Fact]
    public async Task RateLimitedPollWaitsItsRetryAfter()
    {
        LinkToken.Forget(Launcher);
        var link = new LinkServer();
        link.Polls.Enqueue((HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 30}"""));
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        var linking = flow.RunAsync(_ => { });
        await Until(() => clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        await Until(() => Polls(link) == 1 && clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(1, Polls(link));
        clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => Polls(link) == 2);
        Assert.False(linking.IsCompleted);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "link_denied"}""", LinkOutcome.Denied)]
    [InlineData(HttpStatusCode.Gone, """{"ok": false, "error": "link_expired"}""", LinkOutcome.Expired)]
    [InlineData(HttpStatusCode.Conflict, """{"ok": false, "error": "too_many_links"}""", LinkOutcome.TooManyLinks)]
    public async Task LinkEndsWithoutAToken(HttpStatusCode status, string body, LinkOutcome outcome)
    {
        LinkToken.Forget(Launcher);
        var link = new LinkServer();
        link.Polls.Enqueue((status, body));
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        var linking = flow.RunAsync(_ => { });
        await Until(() => clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(outcome, await linking);
        Assert.Null(LinkToken.Read(Launcher));
    }

    [Fact]
    public async Task LinkCodeRunsOut()
    {
        LinkToken.Forget(Launcher);
        var link = new LinkServer();
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        var linking = flow.RunAsync(_ => { });
        for (int polled = 0; !linking.IsCompleted; polled++)
        {
            await Until(() => linking.IsCompleted || (Polls(link) == polled && clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5)));
            clock.Advance(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(LinkOutcome.Expired, await linking);
        Assert.Equal(119, Polls(link));
    }

    [Fact]
    public async Task UnlinkForgetsTheToken()
    {
        var link = new LinkServer();
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        Assert.Equal(SyncFailure.None, await flow.UnlinkAsync());
        Assert.Null(LinkToken.Read(Launcher));
        Assert.Equal(["/api/sync/unlink"], link.Seen);
    }

    [Fact]
    public async Task UnlinkOfALinkAlreadyEndedForgetsTheToken()
    {
        var link = new LinkServer { Unlink = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""") };
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        Assert.Equal(SyncFailure.None, await flow.UnlinkAsync());
        Assert.Null(LinkToken.Read(Launcher));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncFailure.Off)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "server_busy"}""", SyncFailure.Busy)]
    [InlineData(HttpStatusCode.BadGateway, "", SyncFailure.Unreachable)]
    public async Task UnlinkTheServerDidntTakeKeepsTheToken(HttpStatusCode status, string body, SyncFailure failure)
    {
        var link = new LinkServer { Unlink = (status, body) };
        var flow = new LinkFlow(new SyncApi(new HttpClient(link), Api, clock), Launcher, clock);
        Assert.Equal(failure, await flow.UnlinkAsync());
        Assert.NotNull(LinkToken.Read(Launcher));
    }
}
