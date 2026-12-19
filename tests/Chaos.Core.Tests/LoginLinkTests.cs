using System.Net;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class LoginLinkTests : IDisposable
{
    static readonly Uri Api = ServerEndpoints.Public.Api;
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-loginlink-" + Guid.NewGuid().ToString("N"));
    readonly SyncApiTests.FakeServer server = new();
    readonly ManualClock clock = new();
    string ticket = "1." + new string('t', 43);

    public LoginLinkTests() =>
        server.Answer = (path, _) => path switch
        {
            "/api/sync/ticket" => (HttpStatusCode.OK, $$"""{"ok": true, "ticket": "{{ticket}}"}"""),
            "/api/sync/unlink" => (HttpStatusCode.OK, """{"ok": true}"""),
            "/api/sync/login" => (HttpStatusCode.OK, """{"ok": true, "login": "linked"}"""),
            _ => (HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}"""),
        };

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    string Launcher => Path.Combine(root, "launcher");
    string Saves => Path.Combine(root, "saves");

    SyncApi Sync() => new(new HttpClient(server), Api, clock);

    LoginLink Link(out DeckSync decks)
    {
        var api = Sync();
        decks = new DeckSync(api, Launcher, clock);
        return new LoginLink(api, Launcher, decks, clock);
    }

    LoginLink Link() => Link(out _);

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 2000 && !done(); i++)
            await Task.Delay(5);
        Assert.True(done());
    }

    string? Secret => LinkToken.Read(Launcher);

    [Fact]
    public async Task TheFirstTicketMakesTheSecretOnceAndKeepsIt()
    {
        var link = Link();
        Assert.False(link.HasToken);
        var first = await link.TicketAsync();
        Assert.Equal(ticket, first.Ticket);
        string made = Secret!;
        Assert.Equal(43, made.Length);
        Assert.All(made, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        await link.TicketAsync();
        await Link().TicketAsync();
        Assert.Equal(made, Secret);
        Assert.All(server.Seen, seen => Assert.Equal("Bearer " + made, seen.Auth));
        Assert.Equal(["/api/sync/ticket", "/api/sync/ticket", "/api/sync/ticket"], server.Seen.Select(seen => seen.Path));
        Assert.All(server.Seen, seen => Assert.Equal("{}", seen.Body));
    }

    [Fact]
    public async Task EachNewSecretIsDifferent()
    {
        var link = Link();
        await link.TicketAsync();
        string one = Secret!;
        LinkToken.Forget(Launcher);
        await link.TicketAsync();
        Assert.NotEqual(one, Secret);
    }

    [Fact]
    public async Task ASecretThatCannotBeKeptIsNeverUsed()
    {
        Directory.CreateDirectory(Path.Combine(Launcher, ServerFiles.For(Api).Link));
        var result = await Link().TicketAsync();
        Assert.Null(result.Ticket);
        Assert.Empty(server.Seen);
    }

    [Fact]
    public async Task ASecretIsNotMadeWhileTheRecordCannotBeCleared()
    {
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, ServerFiles.For(Api).Lock, Launcher, out var held));
        using var other = held;
        var result = await Link().TicketAsync();
        Assert.Null(result.Ticket);
        Assert.Null(Secret);
        Assert.Empty(server.Seen);
    }

    [Fact]
    public async Task ANewSecretClearsWhatTheOldOneKnew()
    {
        new SyncRecord { Names = ["Zero"], NotBefore = clock.GetUtcNow().AddMinutes(5) }.Save(Launcher);
        await Link().TicketAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Null(record.Names);
        Assert.Null(record.NotBefore);
    }

    [Fact]
    public async Task AKeptSecretKeepsWhatItKnew()
    {
        LinkToken.Write(Launcher, "secret_0123456789");
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        await Link().TicketAsync();
        Assert.Equal(["Zero"], SyncRecord.Load(Launcher).Names);
    }

    [Fact]
    public async Task AnEndedSecretGivesANewSecretAndATicketInOneGo()
    {
        LinkToken.Write(Launcher, "old_0123456789");
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        server.Answer = (path, _) => path == "/api/sync/ticket" && server.Seen.Count(seen => seen.Path == path) == 1
            ? (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": "password"}""")
            : (HttpStatusCode.OK, $$"""{"ok": true, "ticket": "{{ticket}}"}""");
        var result = await Link().TicketAsync();
        Assert.Equal(ticket, result.Ticket);
        Assert.Equal(2, server.Seen.Count);
        Assert.Equal("Bearer old_0123456789", server.Seen[0].Auth);
        Assert.NotEqual("Bearer old_0123456789", server.Seen[1].Auth);
        Assert.Equal("Bearer " + Secret, server.Seen[1].Auth);
        Assert.Null(SyncRecord.Load(Launcher).Names);
    }

    [Fact]
    public async Task AnEndedSecretIsRetriedOnceOnly()
    {
        server.Answer = (_, _) => (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""");
        var result = await Link().TicketAsync();
        Assert.Equal((null, SyncFailure.Ended), (result.Ticket, result.Failure));
        Assert.Equal(2, server.Seen.Count);
        Assert.Null(Secret);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 30}""", SyncFailure.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "server_busy"}""", SyncFailure.Busy)]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncFailure.Off)]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""", SyncFailure.Outdated)]
    [InlineData(HttpStatusCode.BadGateway, "", SyncFailure.Unreachable)]
    public async Task AnyOtherAnswerGivesNoTicketAndKeepsTheSecret(HttpStatusCode status, string body, SyncFailure failure)
    {
        LinkToken.Write(Launcher, "secret_0123456789");
        server.Answer = (_, _) => (status, body);
        var result = await Link().TicketAsync();
        Assert.Equal((null, failure), (result.Ticket, result.Failure));
        Assert.Single(server.Seen);
        Assert.Equal("secret_0123456789", Secret);
    }

    [Fact]
    public async Task ATicketTheGameCannotCarryIsNoTicket()
    {
        ticket = "1.has a space";
        Assert.Null((await Link().TicketAsync()).Ticket);
    }

    [Fact]
    public async Task AskingTakesThreeSecondsAtMost()
    {
        server.Wait = cancel => Task.Delay(Timeout.Infinite, cancel);
        var pending = Link().TicketAsync();
        await Until(() => server.Seen.Count == 1);
        clock.Advance(LoginLink.TicketLimit - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending;
        Assert.Null(result.Ticket);
        Assert.Equal(TimeSpan.FromSeconds(3), LoginLink.TicketLimit);
        Assert.True(LoginLink.TicketLimit < SyncApi.RequestTimeout);
    }

    [Fact]
    public async Task TheRetryAfterAnEndedSecretLivesInTheSameThreeSeconds()
    {
        LinkToken.Write(Launcher, "old_0123456789");
        int asked = 0;
        server.Answer = (_, _) => ++asked == 1
            ? (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""")
            : (HttpStatusCode.OK, $$"""{"ok": true, "ticket": "{{ticket}}"}""");
        server.Wait = cancel => asked == 1 ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask;
        var pending = Link().TicketAsync();
        await Until(() => server.Seen.Count == 2);
        clock.Advance(LoginLink.TicketLimit);
        Assert.Null((await pending).Ticket);
    }

    [Fact]
    public async Task ACancelThrowsAndAsksNothingMore()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Link().TicketAsync(cancel: stop.Token));
    }

    [Theory]
    [InlineData(SyncOutcome.Unreachable, false)]
    [InlineData(SyncOutcome.TimedOut, false)]
    [InlineData(SyncOutcome.Outdated, false)]
    [InlineData(SyncOutcome.Off, false)]
    [InlineData(SyncOutcome.Done, true)]
    [InlineData(SyncOutcome.NotLinked, true)]
    [InlineData(SyncOutcome.Ended, true)]
    [InlineData(SyncOutcome.Busy, true)]
    [InlineData(SyncOutcome.RateLimited, true)]
    [InlineData(SyncOutcome.Locked, true)]
    [InlineData(SyncOutcome.NoFolder, true)]
    [InlineData(SyncOutcome.Unwritable, true)]
    public async Task AnUnreachableServerCostsNoSecondWait(SyncOutcome pass, bool asks)
    {
        var result = await Link().ForPlayAsync(new SyncReport(pass));
        Assert.Equal(asks, server.Seen.Count == 1);
        Assert.Equal(asks, result.Ticket is not null);
        if (pass == SyncOutcome.Outdated)
            Assert.Equal(SyncFailure.Outdated, result.Failure);
    }

    [Fact]
    public async Task NoPassAtAllStillAsks()
    {
        Assert.NotNull((await Link().ForPlayAsync(null)).Ticket);
    }

    [Fact]
    public async Task TurnOffTellsTheServerAndThrowsTheSecretAway()
    {
        var link = Link();
        await link.TicketAsync();
        string made = Secret!;
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        Assert.Equal(SyncFailure.None, await link.TurnOffAsync());
        var seen = server.Seen[^1];
        Assert.Equal(("/api/sync/unlink", "Bearer " + made), (seen.Path, seen.Auth));
        Assert.Null(Secret);
        Assert.Null(SyncRecord.Load(Launcher).Names);
    }

    [Fact]
    public async Task TurnOffWithNoSecretAsksNothing()
    {
        Assert.Equal(SyncFailure.None, await Link().TurnOffAsync());
        Assert.Empty(server.Seen);
    }

    [Fact]
    public async Task TurnOffOfAnEndedSecretThrowsItAwayToo()
    {
        LinkToken.Write(Launcher, "old_0123456789");
        server.Answer = (_, _) => (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""");
        Assert.Equal(SyncFailure.None, await Link().TurnOffAsync());
        Assert.Null(Secret);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "", SyncFailure.Unreachable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "server_busy"}""", SyncFailure.Busy)]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncFailure.Off)]
    public async Task TurnOffTheServerDidNotTakeKeepsTheSecretForTheNextStart(HttpStatusCode status, string body, SyncFailure failure)
    {
        LinkToken.Write(Launcher, "secret_0123456789");
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        server.Answer = (_, _) => (status, body);
        Assert.Equal(failure, await Link().TurnOffAsync());
        Assert.Equal("secret_0123456789", Secret);
        Assert.Equal(["Zero"], SyncRecord.Load(Launcher).Names);
    }

    // The play step as the launcher takes it.

    [Fact]
    public async Task PlayAsksForTheTicketAfterThePassAndOnlyWhenToldTo()
    {
        var fake = new FakeSyncServer { AnySecret = true };
        fake.Add(100123, "Zero", FakeSyncServer.Make("deck1", 40));
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        var start = await schedule.BeforeStartAsync(Saves, pass: true, ticket: true);
        Assert.Equal(SyncOutcome.NotLinked, start.Pass!.Outcome);
        Assert.Equal(fake.Ticket, start.Ticket!.Ticket);
        Assert.Equal(["/api/sync/ticket"], fake.Asked);
        Assert.Empty(fake.Routes);
        fake.Asked.Clear();
        var off = await schedule.BeforeStartAsync(Saves, pass: true, ticket: false);
        Assert.Null(off.Ticket);
        Assert.DoesNotContain("/api/sync/ticket", fake.Asked);
        var running = await schedule.BeforeStartAsync(Saves, pass: false, ticket: true);
        Assert.Null(running.Pass);
        Assert.NotNull(running.Ticket!.Ticket);
    }

    [Fact]
    public async Task PlayWithAnEndedSecretMakesTheNewOneInTheSamePlay()
    {
        var fake = new FakeSyncServer { AnySecret = true, Ended = { "old_0123456789" } };
        LinkToken.Write(Launcher, "old_0123456789");
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        var start = await schedule.BeforeStartAsync(Saves, pass: true, ticket: true);
        Assert.Equal(SyncOutcome.Ended, start.Pass!.Outcome);
        Assert.Equal(fake.Ticket, start.Ticket!.Ticket);
        Assert.NotEqual("old_0123456789", LinkToken.Read(Launcher));
    }

    [Fact]
    public async Task PlayWithAnUnreachableServerWaitsTenSecondsAndNotThirteen()
    {
        var fake = new FakeSyncServer { Wait = (_, cancel) => Task.Delay(Timeout.Infinite, cancel) };
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        var play = schedule.BeforeStartAsync(Saves, pass: true, ticket: true);
        await Until(() => fake.Routes.Count == 1);
        clock.Advance(SyncSchedule.PlayLimit);
        var start = await play;
        Assert.Equal(SyncOutcome.TimedOut, start.Pass!.Outcome);
        Assert.Null(start.Ticket!.Ticket);
        Assert.Empty(fake.Asked);
    }

    [Fact]
    public async Task PlayWithASlowTicketWaitsThreeSecondsMore()
    {
        var fake = new FakeSyncServer { Wait = (path, cancel) => path == "/api/sync/ticket" ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask };
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        fake.Add(100123, "Zero");
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        var play = schedule.BeforeStartAsync(Saves, pass: true, ticket: true);
        await Until(() => fake.Asked.Count == 1);
        clock.Advance(LoginLink.TicketLimit);
        var start = await play;
        Assert.Equal(SyncOutcome.Done, start.Pass!.Outcome);
        Assert.Null(start.Ticket!.Ticket);
    }

    [Fact]
    public async Task AClosedWindowStartsNothing()
    {
        var fake = new FakeSyncServer();
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        using var closed = new CancellationTokenSource();
        closed.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => schedule.BeforeStartAsync(Saves, pass: true, ticket: true, closed: closed.Token));
        Assert.Empty(fake.Asked);
        Assert.Empty(fake.Routes);
    }

    [Fact]
    public async Task AWindowClosedDuringThePassSkipsTheTicket()
    {
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        new SyncRecord { Names = ["Zero"] }.Save(Launcher);
        using var closed = new CancellationTokenSource();
        var fake = new FakeSyncServer { Wait = (_, cancel) => Task.Delay(Timeout.Infinite, cancel) };
        var api = new SyncApi(new HttpClient(fake), Api, clock);
        var decks = new DeckSync(api, Launcher, clock);
        var schedule = new SyncSchedule(decks, clock, login: new LoginLink(api, Launcher, decks, clock));
        var play = schedule.BeforeStartAsync(Saves, pass: true, ticket: true, closed: closed.Token);
        await Until(() => fake.Routes.Count == 1);
        closed.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => play);
        Assert.Empty(fake.Asked);
    }

    // The banner report rides the ticket request.

    [Fact]
    public async Task TheBannerFlagReachesTheTicketRequest()
    {
        var link = Link();
        await link.TicketAsync();
        await link.TicketAsync(banner: true);
        await link.TicketAsync(banner: false);
        Assert.Equal(["{}", """{"banner":true}""", "{}"], server.Seen.Select(seen => seen.Body));
    }

    [Theory]
    [InlineData(true, """{"banner":true}""")]
    [InlineData(false, "{}")]
    public async Task APlayPassesTheBannerFlagOn(bool banner, string body)
    {
        var link = Link(out var decks);
        var schedule = new SyncSchedule(decks, clock, login: link);
        var start = await schedule.BeforeStartAsync(Saves, pass: false, ticket: true, banner);
        Assert.NotNull(start.Ticket!.Ticket);
        Assert.Equal(body, Assert.Single(server.Seen).Body);
    }

    [Fact]
    public async Task APlayWithoutTheFlagSendsNone()
    {
        var link = Link(out var decks);
        var schedule = new SyncSchedule(decks, clock, login: link);
        await schedule.BeforeStartAsync(Saves, pass: false, ticket: true);
        Assert.Equal("{}", Assert.Single(server.Seen).Body);
    }

    [Fact]
    public async Task APlayWithNoTicketSaysNothingOfTheBanner()
    {
        var link = Link(out var decks);
        var schedule = new SyncSchedule(decks, clock, login: link);
        var start = await schedule.BeforeStartAsync(Saves, pass: false, ticket: false, banner: true);
        Assert.Null(start.Ticket);
        Assert.Empty(server.Seen);
    }

    [Theory]
    [InlineData(SyncOutcome.Unreachable)]
    [InlineData(SyncOutcome.Outdated)]
    public async Task ABannerFlagAsksNothingOfAnUnreachableServer(SyncOutcome pass)
    {
        var result = await Link().ForPlayAsync(new SyncReport(pass), banner: true);
        Assert.Null(result.Ticket);
        Assert.Empty(server.Seen);
    }
}
