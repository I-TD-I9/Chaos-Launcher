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
        new SyncRecord { Names = ["Zero"] }.Save(Launcher, files.Record);
        var fake = new FakeSyncServer { Answer = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""") };
        var report = await new DeckSync(new SyncApi(new HttpClient(fake), Api, clock), Launcher, clock).RunAsync(Path.Combine(root, "saves"));
        Assert.Equal(SyncOutcome.Ended, report.Outcome);
        Assert.Null(LinkToken.Read(Launcher, files.Link));
        Assert.Null(SyncRecord.Load(Launcher, files.Record).Names);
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
