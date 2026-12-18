using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class LinkTokenTests : IDisposable
{
    static readonly Uri Api = new("https://api.example.test/");
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-linktoken-" + Guid.NewGuid().ToString("N"));
    readonly SyncApiTests.FakeServer server = new();
    readonly ManualClock clock = new();

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    SyncApi Sync() => new(new HttpClient(server), Api, clock);

    void Serve(Func<string, JsonElement, (HttpStatusCode, string)> answer) => server.Answer = answer;

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 2000 && !done(); i++)
            await Task.Delay(5);
        Assert.True(done());
    }

    [Fact]
    public async Task IntervalAndExpiresInAreClamped()
    {
        Serve((_, _) => (HttpStatusCode.OK, """{"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 99999999, "interval": 2000000000}"""));
        var grant = (await Sync().StartAsync(null)).Value!;
        Assert.Equal((SyncApi.ExpiresMost, SyncApi.IntervalMost), (grant.ExpiresIn, grant.Interval));
        Serve((_, _) => (HttpStatusCode.OK, """{"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 5, "interval": -3}"""));
        grant = (await Sync().StartAsync(null)).Value!;
        Assert.Equal((SyncApi.ExpiresLeast, SyncApi.IntervalLeast), (grant.ExpiresIn, grant.Interval));
    }

    [Fact]
    public async Task PollIntervalsAreClamped()
    {
        Serve((_, _) => (HttpStatusCode.OK, """{"ok": true, "state": "pending", "interval": 2000000000}"""));
        Assert.Equal(SyncApi.IntervalMost, (await Sync().PollAsync("dev", 5)).Value!.Interval);
        Serve((_, _) => (HttpStatusCode.TooManyRequests, """{"ok": false, "error": "slow_down"}"""));
        Assert.Equal(SyncApi.IntervalMost, (await Sync().PollAsync("dev", 58)).Value!.Interval);
    }

    [Fact]
    public async Task FlowWaitsNoLongerThanTheLimitOnAHostileReply()
    {
        Serve((path, _) => path == "/api/launcher/start"
            ? (HttpStatusCode.OK, """{"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 2000000000, "interval": 2000000000}""")
            : (HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 2000000000}"""));
        using var stop = new CancellationTokenSource();
        var flow = new LinkFlow(Sync(), Path.Combine(root, "launcher"), clock);
        var linking = flow.RunAsync(_ => { }, stop.Token);
        var most = TimeSpan.FromSeconds(SyncApi.IntervalMost);
        await Until(() => clock.NextDue(TimeSpan.FromDays(1)) == most);
        clock.Advance(most);
        await Until(() => server.Seen.Count(seen => seen.Path == "/api/launcher/poll") == 1 && clock.NextDue(TimeSpan.FromDays(1)) == most);
        Assert.False(linking.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => linking);
    }

    [Theory]
    [InlineData("BCDF-GHJK-BCDF-GHJK", false)]
    [InlineData("BCDF GHJK", false)]
    [InlineData("BC<F-GHJK", false)]
    [InlineData("", false)]
    [InlineData("BCDF-GHJK", true)]
    [InlineData("0123456789abcdef", true)]
    public async Task OnlyAPlainShortCodeIsShown(string code, bool shown)
    {
        Serve((_, _) => (HttpStatusCode.OK, $$"""{"ok": true, "device_code": "dev", "user_code": "{{code}}"}"""));
        var reply = await Sync().StartAsync(null);
        Assert.Equal(shown, reply.Ok);
    }

    [Fact]
    public void LimitsAreTheServers()
    {
        Assert.Equal(4, SyncApi.CharactersMost);
        Assert.Equal(50, SyncApi.DecksMost);
    }

    static string Tag(string origin) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(origin)))[..8];

    string Launcher => Path.Combine(root, "launcher");

    [Fact]
    public void TokenFileNamedByServer()
    {
        var pub = ServerFiles.For(ServerEndpoints.Public.Api);
        Assert.Equal(("link.bin", "sync.json", "DeckBackups"), (pub.Link, pub.Record, pub.Backups));
        string tag = Tag("https://api.example.test");
        var other = ServerFiles.For(Api);
        Assert.Equal(($"link-{tag}.bin", $"sync-{tag}.json", Path.Combine("DeckBackups", tag)), (other.Link, other.Record, other.Backups));
        Assert.Equal(other, ServerFiles.For(new Uri("https://API.example.test:443/somewhere/")));
        Assert.NotEqual(other.Link, ServerFiles.For(new Uri("https://api.example.test:8443/")).Link);
        Assert.NotEqual(other.Link, ServerFiles.For(new Uri("http://api.example.test/")).Link);
        Assert.Equal(pub, ServerFiles.For(new Uri("https://API.battle-city.net/")));
    }

    [Fact]
    public async Task OtherServerSeesNoToken()
    {
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        var fake = new FakeSyncServer();
        var report = await new DeckSync(new SyncApi(new HttpClient(fake), Api, clock), Launcher, clock).RunAsync(Path.Combine(root, "saves"));
        Assert.Equal(SyncOutcome.NotLinked, report.Outcome);
        Assert.Empty(fake.Routes);
        Assert.Null(LinkToken.Read(Launcher, ServerFiles.For(Api).Link));
        Assert.NotNull(LinkToken.Read(Launcher));
    }

    [Fact]
    public async Task TheOtherServersFilesAreItsOwn()
    {
        var files = ServerFiles.For(Api);
        LinkToken.Write(Launcher, FakeSyncServer.Token, files.Link);
        var fake = new FakeSyncServer();
        fake.Add(100123, "Zero", FakeSyncServer.Make("deck1", 40));
        string saves = Path.Combine(root, "saves");
        Directory.CreateDirectory(Path.Combine(saves, "profiles", "Zero"));
        File.WriteAllBytes(Path.Combine(saves, "profiles", "Zero", "joey.ydc"),
                           YdcFile.Encode(new YdcDeck([.. Enumerable.Range(0x500, 40).Select(n => (ushort)n)], [], [])));
        var report = await new DeckSync(new SyncApi(new HttpClient(fake), Api, clock), Launcher, clock).RunAsync(saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.True(File.Exists(Path.Combine(Launcher, files.Record)));
        Assert.False(File.Exists(Path.Combine(Launcher, SyncRecord.FileName)));
        Assert.Equal(100123, SyncRecord.Load(Launcher, files.Record).Characters.Keys.Select(long.Parse).Single());
        Assert.Single(Directory.GetDirectories(Path.Combine(Launcher, files.Backups, "100123")));
        Assert.False(Directory.Exists(Path.Combine(Launcher, "DeckBackups", "100123")));
    }

    [Theory]
    [InlineData("https://chaos-rebirth.com/account/?next=%2Faccount%2Fsettings%2F", "https://api.battle-city.net/", true)]
    [InlineData("https://CHAOS-REBIRTH.com/account/", "https://api.battle-city.net/", true)]
    [InlineData("http://chaos-rebirth.com/account/", "https://api.battle-city.net/", false)]
    [InlineData("https://chaos-rebirth.com:8443/account/", "https://api.battle-city.net/", false)]
    [InlineData("https://evil.example/account/", "https://api.battle-city.net/", false)]
    [InlineData("https://user:pw@chaos-rebirth.com/account/", "https://api.battle-city.net/", false)]
    [InlineData("https://chaos-rebirth.com.evil.example/", "https://api.battle-city.net/", false)]
    [InlineData("http://127.0.0.1:8080/account/", "https://api.battle-city.net/", false)]
    [InlineData("http://127.0.0.1:8080/account/", "http://127.0.0.1:8080/", true)]
    [InlineData("http://localhost:8080/account/", "http://localhost:8080/", true)]
    [InlineData("http://evil.example/account/", "http://127.0.0.1:8080/", false)]
    [InlineData("ftp://chaos-rebirth.com/", "https://api.battle-city.net/", false)]
    public void VerifyUrlHostRule(string verify, string api, bool opened)
    {
        var page = LinkFlow.PageFor(new Uri(verify), new Uri(api));
        Assert.Equal(opened ? new Uri(verify) : ServerEndpoints.AccountPage, page);
    }

    [Fact]
    public void ALongOrMissingVerifyUrlOpensTheAccountPage()
    {
        Assert.Equal(ServerEndpoints.AccountPage, LinkFlow.PageFor(null, ServerEndpoints.Public.Api));
        var long_ = new Uri("https://chaos-rebirth.com/account/?next=" + new string('a', LinkFlow.PageMost));
        Assert.Equal(ServerEndpoints.AccountPage, LinkFlow.PageFor(long_, ServerEndpoints.Public.Api));
    }

    [Fact]
    public async Task ClientDoesNotFollowRedirects()
    {
        Assert.False(SyncApi.CreateHandler().AllowAutoRedirect);
        using var client = SyncApi.CreateClient();
        Assert.StartsWith("ChaosLauncher/", client.DefaultRequestHeaders.UserAgent.ToString());
        server.Answer = (_, _) => (HttpStatusCode.Found, "{}");
        var reply = await Sync().StateAsync("tok");
        Assert.Equal(SyncFailure.Refused, reply.Failure);
        Assert.Single(server.Seen);
    }

    [Fact]
    public async Task ForgottenOnLinkEnded()
    {
        var files = ServerFiles.For(Api);
        LinkToken.Write(Launcher, FakeSyncServer.Token, files.Link);
        var fake = new FakeSyncServer { Answer = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": "password"}""") };
        var report = await new DeckSync(new SyncApi(new HttpClient(fake), Api, clock), Launcher, clock).RunAsync(Path.Combine(root, "saves"));
        Assert.Equal(SyncOutcome.Ended, report.Outcome);
        Assert.Null(LinkToken.Read(Launcher, files.Link));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 30}""")]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""")]
    public async Task KeptWhenTheServerIsAwayOrBusy(HttpStatusCode status, string body)
    {
        var files = ServerFiles.For(Api);
        LinkToken.Write(Launcher, FakeSyncServer.Token, files.Link);
        var fake = new FakeSyncServer { Answer = (status, body) };
        await new DeckSync(new SyncApi(new HttpClient(fake), Api, clock), Launcher, clock).RunAsync(Path.Combine(root, "saves"));
        Assert.NotNull(LinkToken.Read(Launcher, files.Link));
    }

    const string Linked = """{"ok": true, "state": "linked", "token": "tok_0123456789abcdef", "link": {"label": "Chaos Launcher"}}""";

    void ServeLink(Func<string, (HttpStatusCode, string)>? poll = null) => Serve((path, _) => path switch
    {
        "/api/launcher/start" => (HttpStatusCode.OK, """{"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 600, "interval": 5}"""),
        "/api/launcher/poll" => poll?.Invoke(path) ?? (HttpStatusCode.OK, Linked),
        "/api/sync/unlink" => (HttpStatusCode.OK, """{"ok": true}"""),
        _ => (HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}"""),
    });

    async Task<LinkOutcome> RunFlow(LinkFlow flow, CancellationToken cancel = default)
    {
        var linking = flow.RunAsync(_ => { }, cancel);
        await Until(() => linking.IsCompleted || clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        return await linking;
    }

    [Fact]
    public async Task ALinkIsKept()
    {
        ServeLink();
        var flow = new LinkFlow(Sync(), Launcher, clock);
        Assert.Equal(LinkOutcome.Linked, await RunFlow(flow));
        Assert.Equal("tok_0123456789abcdef", LinkToken.Read(Launcher, ServerFiles.For(Api).Link));
        Assert.DoesNotContain(server.Seen, seen => seen.Path == "/api/sync/unlink");
    }

    [Fact]
    public async Task UnsavableTokenIsUnlinkedOnTheServer()
    {
        ServeLink();
        var files = ServerFiles.For(Api);
        Directory.CreateDirectory(Path.Combine(Launcher, files.Link));
        var flow = new LinkFlow(Sync(), Launcher, clock);
        await Assert.ThrowsAnyAsync<Exception>(() => RunFlow(flow));
        var unlink = Assert.Single(server.Seen, seen => seen.Path == "/api/sync/unlink");
        Assert.Equal("Bearer tok_0123456789abcdef", unlink.Auth);
        Assert.Null(LinkToken.Read(Launcher, files.Link));
    }

    [Fact]
    public async Task CancelAfterLinkedAnswerUnlinks()
    {
        using var stop = new CancellationTokenSource();
        ServeLink(_ =>
        {
            stop.Cancel();
            return (HttpStatusCode.OK, Linked);
        });
        var flow = new LinkFlow(Sync(), Launcher, clock);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunFlow(flow, stop.Token));
        Assert.Single(server.Seen, seen => seen.Path == "/api/sync/unlink");
        Assert.Null(LinkToken.Read(Launcher, ServerFiles.For(Api).Link));
    }

    [Fact]
    public async Task ALinkClearsTheEndedLineAndKeepsTheCharacters()
    {
        ServeLink();
        var files = ServerFiles.For(Api);
        var before = new SyncRecord { EndedWhy = "password", EndedAt = DateTimeOffset.UtcNow };
        before.Start(100123, "Zero");
        before.Save(Launcher, files.Record);
        Assert.Equal(LinkOutcome.Linked, await RunFlow(new LinkFlow(Sync(), Launcher, clock)));
        var after = SyncRecord.Load(Launcher, files.Record);
        Assert.Equal((null, null, "Chaos Launcher"), (after.EndedWhy, after.EndedAt, after.Label));
        Assert.NotNull(after.Of(100123));
    }

    [Fact]
    public async Task CancelWhileAPollHangsEndsWithinTheGrace()
    {
        ServeLink();
        int polls = 0;
        server.Wait = cancel => ++polls < 2 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancel);
        using var stop = new CancellationTokenSource();
        var flow = new LinkFlow(Sync(), Launcher, clock);
        var linking = flow.RunAsync(_ => { }, stop.Token);
        await Until(() => linking.IsCompleted || clock.NextDue(TimeSpan.FromMinutes(1)) == TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        await Until(() => polls == 2);
        stop.Cancel();
        await Task.Delay(50);
        Assert.False(linking.IsCompleted);
        clock.Advance(LinkFlow.PollGrace);
        Assert.Same(linking, await Task.WhenAny(linking, Task.Delay(TimeSpan.FromSeconds(5))));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => linking);
    }

    [Fact]
    public async Task LongMessageIsCut()
    {
        string noisy = "Too\u0007 long.\n " + new string('x', 300);
        Serve((_, _) => (HttpStatusCode.OK, $$"""
            {"ok": true, "active": null, "results": [{"op": "save", "name": "a", "outcome": "refused", "error": "no_room", "message": "{{noisy.Replace("\u0007", "\\u0007").Replace("\n", "\\n")}}"}]}
            """));
        var push = await Sync().PushAsync("tok", 1, [PushChange.Save("a", null, [])]);
        string message = push.Value!.Results[0].Message!;
        Assert.Equal(SyncApi.MessageMost, message.Length);
        Assert.StartsWith("Too long. xxx", message);
        Assert.DoesNotContain(message, char.IsControl);
        Serve((_, _) => (HttpStatusCode.OK, """{"ok": true, "active": null, "results": [{"op": "save", "name": "a", "outcome": "refused", "error": "no_room"}]}"""));
        Assert.Null((await Sync().PushAsync("tok", 1, [PushChange.Save("a", null, [])])).Value!.Results[0].Message);
    }
}
