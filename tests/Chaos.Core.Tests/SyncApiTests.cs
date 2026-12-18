using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class SyncApiTests : IDisposable
{
    static readonly Uri Api = new("https://api.example.test/");
    const string Token = "tok_abcdefghijklmnopqrstuvwxyz0123456789ABCDE";
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-link-" + Guid.NewGuid().ToString("N"));
    readonly FakeServer server = new();
    readonly ManualClock clock = new();

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    internal sealed class FakeServer : HttpMessageHandler
    {
        public Func<string, JsonElement, (HttpStatusCode, string)>? Answer { get; set; }

        public Func<CancellationToken, Task>? Wait { get; set; }

        public List<(string Path, string? Auth, string? Agent, string? Type, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel);
            lock (Seen)
                Seen.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(),
                          request.Headers.UserAgent.ToString(), request.Content?.Headers.ContentType?.MediaType, body));
            if (Wait is { } wait)
                await wait(cancel);
            using var json = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            var (status, reply) = Answer?.Invoke(request.RequestUri!.AbsolutePath, json.RootElement.Clone())
                                  ?? (HttpStatusCode.NotFound, """{"ok": false, "error": "not_found", "message": "There is nothing here."}""");
            return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    SyncApi Sync()
    {
        var http = new HttpClient(server);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ChaosLauncher", "0.9.1"));
        return new SyncApi(http, Api, clock);
    }

    void Serve(HttpStatusCode status, string body) => server.Answer = (_, _) => (status, body);

    [Fact]
    public async Task StartsAGrant()
    {
        Serve(HttpStatusCode.OK, """
            {"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK", "expires_in": 600, "interval": 5,
             "verify_url": "https://chaos-rebirth.com/account/?next=%2Faccount%2Fsettings%2F"}
            """);
        var reply = await Sync().StartAsync("Den PC");
        Assert.True(reply.Ok);
        Assert.Equal(new LinkGrant("dev", "BCDF-GHJK", 600, 5, new Uri("https://chaos-rebirth.com/account/?next=%2Faccount%2Fsettings%2F")),
                     reply.Value);
        var seen = server.Seen.Single();
        Assert.Equal("/api/launcher/start", seen.Path);
        Assert.Equal("""{"label":"Den PC"}""", seen.Body);
        Assert.Equal("application/json", seen.Type);
        Assert.Equal("ChaosLauncher/0.9.1", seen.Agent);
        Assert.Null(seen.Auth);
    }

    [Fact]
    public async Task StartWithoutLabelSendsEmptyObject()
    {
        Serve(HttpStatusCode.OK, """{"ok": true, "device_code": "dev", "user_code": "BCDF-GHJK"}""");
        var reply = await Sync().StartAsync(null);
        Assert.Equal("{}", server.Seen.Single().Body);
        Assert.Equal(5, reply.Value!.Interval);
        Assert.Null(reply.Value.VerifyUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""", SyncFailure.Outdated)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 120}""", SyncFailure.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "server_busy"}""", SyncFailure.Busy)]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncFailure.Off)]
    [InlineData(HttpStatusCode.BadRequest, """{"ok": false, "error": "bad_request"}""", SyncFailure.Refused)]
    [InlineData(HttpStatusCode.BadGateway, "<html>", SyncFailure.Unreachable)]
    [InlineData(HttpStatusCode.OK, """{"ok": true}""", SyncFailure.Refused)]
    [InlineData(HttpStatusCode.OK, "not json", SyncFailure.Refused)]
    public async Task StartRefusals(HttpStatusCode status, string body, SyncFailure failure)
    {
        Serve(status, body);
        var reply = await Sync().StartAsync(null);
        Assert.False(reply.Ok);
        Assert.Equal(failure, reply.Failure);
    }

    [Fact]
    public async Task RateLimitCarriesItsWait()
    {
        Serve(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 120}""");
        Assert.Equal(120, (await Sync().StartAsync(null)).RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"ok": true, "state": "pending", "interval": 10}""", PollState.Pending, 10)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "slow_down", "retry_after": 5}""", PollState.SlowDown, 10)]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "link_denied"}""", PollState.Denied, 5)]
    [InlineData(HttpStatusCode.Gone, """{"ok": false, "error": "link_expired"}""", PollState.Expired, 5)]
    [InlineData(HttpStatusCode.Conflict, """{"ok": false, "error": "too_many_links"}""", PollState.TooManyLinks, 5)]
    public async Task PollStates(HttpStatusCode status, string body, PollState state, int interval)
    {
        Serve(status, body);
        var reply = await Sync().PollAsync("dev", 5);
        Assert.True(reply.Ok);
        Assert.Equal(state, reply.Value!.State);
        Assert.Equal(interval, reply.Value.Interval);
        Assert.Equal("""{"device_code":"dev"}""", server.Seen.Single().Body);
    }

    [Fact]
    public async Task SlowDownKeepsGrowing()
    {
        Serve(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "slow_down", "retry_after": 10}""");
        var api = Sync();
        int interval = 5;
        for (int i = 0; i < 3; i++)
            interval = (await api.PollAsync("dev", interval)).Value!.Interval;
        Assert.Equal(20, interval);
    }

    [Fact]
    public async Task PollHandsTheTokenOver()
    {
        Serve(HttpStatusCode.OK, """
            {"ok": true, "state": "linked", "token": "abc", "link": {"id": 12, "label": "Den PC", "created": "2026-12-05T10:00:05Z"}}
            """);
        var reply = await Sync().PollAsync("dev", 5);
        Assert.Equal(new LinkPoll(PollState.Linked, 5, "abc", "Den PC"), reply.Value);
    }

    [Fact]
    public async Task PollOnAServerWithoutSyncIsOff()
    {
        var reply = await Sync().PollAsync("dev", 5);
        Assert.Equal(SyncFailure.Off, reply.Failure);
    }

    [Fact]
    public async Task ReadsState()
    {
        Serve(HttpStatusCode.OK, """
            {"ok": true, "link": {"id": 12, "label": "Chaos Launcher", "created": "2026-12-05T10:00:05Z"},
             "characters": [{"id": 100123, "slot": 0, "name": "Zero", "name_hex": "5a65726f",
                             "folder_ok": true, "starter_owed": false, "active": "deck1",
                             "decks": [{"name": "deck1", "rev": 3, "version": "7.3"}]},
                            {"id": 100124, "slot": 1, "name": "Old", "name_hex": "4f6c642e", "folder_ok": false,
                             "active": null, "decks": []}]}
            """);
        var reply = await Sync().StateAsync(Token);
        var state = reply.Value!;
        Assert.Equal("Chaos Launcher", state.Label);
        Assert.Equal(2, state.Characters.Count);
        var zero = state.Characters[0];
        Assert.Equal(100123, zero.Id);
        Assert.Equal("5a65726f", zero.NameHex);
        Assert.True(zero.FolderOk);
        Assert.Equal("deck1", zero.Active);
        Assert.Equal([new SyncDeckVersion("deck1", "7.3")], zero.Decks);
        Assert.False(state.Characters[1].FolderOk);
        Assert.Null(state.Characters[1].Active);
        var seen = server.Seen.Single();
        Assert.Equal("/api/sync/state", seen.Path);
        Assert.Equal("Bearer " + Token, seen.Auth);
        Assert.Equal("{}", seen.Body);
    }

    static string CharacterJson(int id, string extra = "", string decks = "") =>
        $$"""{"id": {{id}}, "slot": 0, "name": "Zero", "name_hex": "5a65726f", "folder_ok": true, "active": null, "decks": [{{decks}}]{{extra}}}""";

    [Fact]
    public async Task ReadsWhatWasDeletedOnPurpose()
    {
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1, ", \"deleted\": [101, 205]")}}, {{CharacterJson(2, ", \"deleted\": []")}}]}""");
        var characters = (await Sync().StateAsync(Token)).Value!.Characters;
        Assert.Equal([101L, 205L], characters[0].Deleted!.Order());
        Assert.NotNull(characters[1].Deleted);
        Assert.Empty(characters[1].Deleted!);
        Assert.False(characters[0].Odd);
    }

    [Theory]
    [InlineData("")]
    [InlineData(", \"deleted\": null")]
    [InlineData(", \"deleted\": \"101\"")]
    [InlineData(", \"deleted\": [101, \"x\"]")]
    [InlineData(", \"deleted\": [1.5]")]
    [InlineData(", \"deleted\": {\"a\": 1}")]
    public async Task AnAbsentOrOddDeletedListCountsAsNotSent(string extra)
    {
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1, extra)}}]}""");
        var character = (await Sync().StateAsync(Token)).Value!.Characters[0];
        Assert.Null(character.Deleted);
        Assert.False(character.Odd);
    }

    [Fact]
    public async Task ATooLongDeletedListCountsAsNotSent()
    {
        string many = string.Join(",", Enumerable.Range(1, SyncApi.DeletedMost + 1));
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1, ", \"deleted\": [" + many + "]")}}]}""");
        Assert.Null((await Sync().StateAsync(Token)).Value!.Characters[0].Deleted);
        string most = string.Join(",", Enumerable.Range(1, SyncApi.DeletedMost));
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1, ", \"deleted\": [" + most + "]")}}]}""");
        Assert.Equal(SyncApi.DeletedMost, (await Sync().StateAsync(Token)).Value!.Characters[0].Deleted!.Count);
    }

    [Fact]
    public async Task FiveCharactersRefuseTheReply()
    {
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{string.Join(",", Enumerable.Range(1, 5).Select(id => CharacterJson(id)))}}]}""");
        Assert.Equal(SyncFailure.Refused, (await Sync().StateAsync(Token)).Failure);
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{string.Join(",", Enumerable.Range(1, 4).Select(id => CharacterJson(id)))}}]}""");
        Assert.Equal(4, (await Sync().StateAsync(Token)).Value!.Characters.Count);
    }

    [Fact]
    public async Task CharacterWithoutAnIdRefusesTheReply()
    {
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1)}}, {"name_hex": "5a65726f", "folder_ok": true, "active": null, "decks": []}]}""");
        Assert.Equal(SyncFailure.Refused, (await Sync().StateAsync(Token)).Failure);
    }

    [Theory]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "active": null, "decks": []}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": "yes", "active": null, "decks": []}""")]
    [InlineData("""{"id": 1, "folder_ok": true, "active": null, "decks": []}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "decks": []}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "active": 3, "decks": []}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "active": null}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "active": null, "decks": [{"name": "a"}]}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "active": null, "decks": [{"name": "..\\x", "version": "1.1"}]}""")]
    [InlineData("""{"id": 1, "name_hex": "5a65726f", "folder_ok": true, "active": null, "decks": [{"name": "toolongname", "version": "1.1"}]}""")]
    public async Task OddCharacterEntryIsRefusedForThePass(string character)
    {
        string fine = CharacterJson(2, decks: """{"name": "deck1", "version": "1.1"}""");
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{character}}, {{fine}}]}""");

        var characters = (await Sync().StateAsync(Token)).Value!.Characters;
        Assert.True(characters[0].Odd);
        Assert.Empty(characters[0].Decks);
        Assert.False(characters[1].Odd);
        Assert.Single(characters[1].Decks);
    }

    [Fact]
    public async Task MoreThanFiftyDecksRefuseTheCharacter()
    {
        string many(int n) => string.Join(",", Enumerable.Range(1, n).Select(i => $$"""{"name": "d{{i}}", "version": "1.1"}"""));
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "characters": [{{CharacterJson(1, decks: many(51))}}, {{CharacterJson(2, decks: many(50))}}]}""");
        var characters = (await Sync().StateAsync(Token)).Value!.Characters;
        Assert.True(characters[0].Odd);
        Assert.False(characters[1].Odd);
        Assert.Equal(50, characters[1].Decks.Count);
    }

    [Theory]
    [InlineData("""{"ok": true, "active": null, "decks": [{"name": "a", "version": "1.1", "ydc": null}, {"name": "b", "ydc": null}]}""")]
    [InlineData("""{"ok": true, "active": null, "decks": [{"name": "..\\x", "version": "1.1", "ydc": null}]}""")]
    [InlineData("""{"ok": true, "active": null, "decks": [{"name": "a", "version": "1.1"}]}""")]
    [InlineData("""{"ok": true, "active": null, "decks": [{"name": "a", "version": "1.1", "ydc": 5}]}""")]
    public async Task OddPullEntryRefusesThePull(string body)
    {
        Serve(HttpStatusCode.OK, body);
        Assert.Equal(SyncFailure.Refused, (await Sync().PullAsync(Token, 1)).Failure);
    }

    [Fact]
    public async Task MoreThanFiftyDecksRefuseThePull()
    {
        string many(int n) => string.Join(",", Enumerable.Range(1, n).Select(i => $$"""{"name": "d{{i}}", "version": "1.1", "ydc": null}"""));
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "active": null, "decks": [{{many(51)}}]}""");
        Assert.Equal(SyncFailure.Refused, (await Sync().PullAsync(Token, 1)).Failure);
        Serve(HttpStatusCode.OK, $$"""{"ok": true, "active": null, "decks": [{{many(50)}}]}""");
        Assert.Equal(50, (await Sync().PullAsync(Token, 1)).Value!.Decks.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": "password"}""", SyncFailure.Ended, "password")]

    [InlineData(HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""", SyncFailure.Ended, null)]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""", SyncFailure.Off, "not_found")]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "no_character"}""", SyncFailure.NoCharacter, "no_character")]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""", SyncFailure.Outdated, "launcher_outdated")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 60}""", SyncFailure.RateLimited, "rate_limited")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "rules_unavailable"}""", SyncFailure.Busy, "rules_unavailable")]
    [InlineData(HttpStatusCode.UnsupportedMediaType, """{"ok": false, "error": "bad_request"}""", SyncFailure.Refused, "bad_request")]
    public async Task SyncRefusals(HttpStatusCode status, string body, SyncFailure failure, string? why)
    {
        Serve(status, body);
        var reply = await Sync().PullAsync(Token, 100123);
        Assert.Equal(failure, reply.Failure);
        Assert.Equal(why, reply.Why);
    }

    [Fact]
    public async Task PullsDecksAsFiles()
    {
        byte[] file = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Serve(HttpStatusCode.OK, $$"""
            {"ok": true, "character": {"id": 100123, "slot": 0, "name": "Zero", "name_hex": "5a65726f", "folder_ok": true},
             "active": "deck1", "collection_rev": "a41c09e2",
             "decks": [{"name": "deck1", "rev": 3, "version": "7.3", "updated": "2026-12-05T10:00:00Z",
                        "ydc": "{{Convert.ToBase64String(file)}}", "playable": true, "problems": [], "warnings": []},
                       {"name": "huge", "rev": 1, "version": "8.1", "ydc": null, "playable": false,
                        "problems": [{"code": "too_big", "message": "..."}]}]}
            """);
        var pull = (await Sync().PullAsync(Token, 100123, ["deck1", "huge"])).Value!;
        Assert.Equal("deck1", pull.Active);
        Assert.Equal(2, pull.Decks.Count);
        Assert.Equal(file, pull.Decks[0].Ydc);
        Assert.True(pull.Decks[0].Playable);
        Assert.Null(pull.Decks[1].Ydc);
        Assert.False(pull.Decks[1].Playable);
        Assert.Equal("""{"character_id":100123,"names":["deck1","huge"]}""", server.Seen.Single().Body);
    }

    [Fact]
    public async Task PullOfEveryDeckSendsNoNames()
    {
        Serve(HttpStatusCode.OK, """{"ok": true, "active": null, "decks": []}""");
        await Sync().PullAsync(Token, 7);
        Assert.Equal("""{"character_id":7}""", server.Seen.Single().Body);
    }

    [Fact]
    public async Task PushesChangesInOrder()
    {
        Serve(HttpStatusCode.OK, """
            {"ok": true, "active": "deck1", "results": [
              {"op": "save", "name": "deck1", "outcome": "saved", "deck": {"name": "deck1", "rev": 4, "version": "7.4"}, "new": false},
              {"op": "save", "name": "kaiba", "outcome": "kept_both", "deck": {"name": "kaiba", "rev": 2, "version": "3.2"},
               "copy": {"name": "kaiba~2", "rev": 1, "version": "9.1"}},
              {"op": "delete", "name": "old", "outcome": "deleted", "active": "deck1"},
              {"op": "active", "name": "deck1", "outcome": "refused", "error": "rate_limited", "message": "...", "retry_after": 30}]}
            """);
        byte[] file = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var push = (await Sync().PushAsync(Token, 100123,
                                           [PushChange.Save("deck1", "7.3", file), PushChange.Save("kaiba", null, file),
                                            PushChange.Delete("old", "4.2"), PushChange.Active("deck1", null)])).Value!;
        Assert.Equal("""
            {"character_id":100123,"changes":[{"op":"save","name":"deck1","base":"7.3","ydc":"AQAAAAAAAAAAAAAAAAAAAAA="},{"op":"save","name":"kaiba","base":null,"ydc":"AQAAAAAAAAAAAAAAAAAAAAA="},{"op":"delete","name":"old","base":"4.2"},{"op":"active","name":"deck1","base_active":null}]}
            """.Trim(), server.Seen.Single().Body);
        Assert.Equal("deck1", push.Active);
        Assert.Equal(new PushResult("save", "deck1", "saved", new SyncDeckVersion("deck1", "7.4")), push.Results[0]);
        Assert.Equal(new SyncDeckVersion("kaiba~2", "9.1"), push.Results[1].Copy);
        Assert.Equal("deck1", push.Results[2].Active);
        Assert.Equal(("refused", "rate_limited", 30), (push.Results[3].Outcome, push.Results[3].Error, push.Results[3].RetryAfter));
    }

    [Fact]
    public async Task PushRefusesMoreThanTheServerTakes()
    {
        var changes = Enumerable.Range(0, SyncApi.ChangesMost + 1).Select(i => PushChange.Delete("d" + i, "1.1")).ToList();
        await Assert.ThrowsAsync<ArgumentException>(() => Sync().PushAsync(Token, 1, changes));
        Assert.Empty(server.Seen);
    }

    static byte[] Plusses(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)((i % 3) switch { 0 => 0xFB, 1 => 0xEF, _ => 0xBE }))];

    [Fact]
    public async Task FullPushOfTheLargestDecksFitsTheServersLimit()
    {
        Serve(HttpStatusCode.OK, """{"ok": true, "active": null, "results": []}""");
        var changes = Enumerable.Range(0, SyncApi.ChangesMost)
                                .Select(i => PushChange.Save($"deck{i:D4}", "1733700000.99999", Plusses(YdcFile.Most))).ToList();
        await Sync().PushAsync(Token, 100123, changes);
        string body = server.Seen.Single().Body;
        Assert.Contains("++++", body);
        Assert.InRange(Encoding.UTF8.GetByteCount(body), 0, SyncApi.BodyMost);
        Assert.Single(SyncApi.Batches(100123, changes));
    }

    [Fact]
    public void BatchesKeepEachPushUnderTheServersLimit()
    {
        var changes = Enumerable.Range(0, SyncApi.ChangesMost).Select(i => PushChange.Save($"d{i}", "1.1", Plusses(400))).ToList();
        var batches = SyncApi.Batches(1, changes).ToList();
        Assert.True(batches.Count > 1);
        Assert.All(batches, batch => Assert.InRange(SyncApi.PushSize(1, batch), 0, SyncApi.BodyMost));
        Assert.Equal(changes, batches.SelectMany(batch => batch));
        var many = Enumerable.Range(0, SyncApi.ChangesMost + 5).Select(i => PushChange.Delete("d" + i, "1.1")).ToList();
        Assert.Equal([SyncApi.ChangesMost, 5], SyncApi.Batches(1, many).Select(batch => batch.Count));
    }

    [Fact]
    public async Task TooLargeIsItsOwnFailure()
    {
        Serve(HttpStatusCode.RequestEntityTooLarge, """{"ok": false, "error": "bad_request", "message": "The request body is too large."}""");
        Assert.Equal(SyncFailure.TooLarge, (await Sync().PushAsync(Token, 1, [PushChange.Delete("d", "1.1")])).Failure);
    }

    [Fact]
    public async Task Unlinks()
    {
        Serve(HttpStatusCode.OK, """{"ok": true}""");
        Assert.Equal(SyncFailure.None, await Sync().UnlinkAsync(Token));
        Assert.Equal(("/api/sync/unlink", "Bearer " + Token), (server.Seen.Single().Path, server.Seen.Single().Auth));
    }

    [Fact]
    public async Task SlowServerTimesOut()
    {
        server.Wait = cancel => Task.Delay(Timeout.Infinite, cancel);
        var pending = Sync().StateAsync(Token);
        while (server.Seen.Count == 0)
            await Task.Yield();
        clock.Advance(SyncApi.RequestTimeout);
        var reply = await pending;
        Assert.Equal(SyncFailure.Unreachable, reply.Failure);
    }

    [Fact]
    public async Task CallerCancellingThrows()
    {
        server.Wait = cancel => Task.Delay(Timeout.Infinite, cancel);
        using var cancel = new CancellationTokenSource();
        var pending = Sync().StateAsync(Token, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public void TokenRoundTripsThroughDpapi()
    {
        LinkToken.Write(root, Token);
        byte[] stored = File.ReadAllBytes(Path.Combine(root, LinkToken.FileName));
        Assert.DoesNotContain(Token, Encoding.ASCII.GetString(stored));
        Assert.Equal(Token, LinkToken.Read(root));
    }

    [Fact]
    public void ForgottenTokenIsGone()
    {
        LinkToken.Write(root, Token);
        LinkToken.Forget(root);
        Assert.Null(LinkToken.Read(root));
        Assert.False(File.Exists(Path.Combine(root, LinkToken.FileName)));
    }

    [Fact]
    public void DamagedTokenFileReadsAsNone()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, LinkToken.FileName), Encoding.ASCII.GetBytes(Token));
        Assert.Null(LinkToken.Read(root));
        Assert.Null(LinkToken.Read(Path.Combine(root, "missing")));
    }

    [Fact]
    public void ServerInfoReadsLauncherSync()
    {
        using var json = JsonDocument.Parse("""
            {"ok": true, "launcher": {"min": "0.9.1"},
             "launcher_sync": {"enabled": true, "code_length": 8, "link_days_unused": 90, "links_most": 5}}
            """);
        Assert.Equal(new LauncherSyncInfo(8, 5), ServerInfo.Parse(json.RootElement)!.Sync);
    }

    [Theory]
    [InlineData("""{"ok": true}""")]
    [InlineData("""{"ok": true, "launcher_sync": {"enabled": false}}""")]
    [InlineData("""{"ok": true, "launcher_sync": true}""")]
    public void ServerInfoWithoutSync(string body)
    {
        using var json = JsonDocument.Parse(body);
        Assert.Null(ServerInfo.Parse(json.RootElement)!.Sync);
    }
}
