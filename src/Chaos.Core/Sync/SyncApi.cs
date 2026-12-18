using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Chaos.Sync;

public enum SyncFailure
{
    None,
    Off,
    Ended,
    Outdated,
    RateLimited,
    Busy,
    NoCharacter,
    TooLarge,
    Unreachable,
    Refused,
}

public sealed record SyncReply<T>(T? Value, SyncFailure Failure = SyncFailure.None, string? Why = null, int? RetryAfter = null)
    where T : class
{
    public bool Ok => Failure == SyncFailure.None && Value is not null;
}

public sealed record LinkGrant(string DeviceCode, string UserCode, int ExpiresIn, int Interval, Uri? VerifyUrl);

public enum PollState
{
    Pending,
    SlowDown,
    Linked,
    Denied,
    Expired,
    TooManyLinks,
}

public sealed record LinkPoll(PollState State, int Interval, string? Token = null, string? Label = null);

public sealed record SyncDeckVersion(string Name, string Version);

public sealed record SyncCharacter(long Id, string NameHex, bool FolderOk, string? Active, IReadOnlyList<SyncDeckVersion> Decks,
                                   bool Odd = false, string? Name = null, IReadOnlySet<long>? Deleted = null);

public sealed record SyncState(string? Label, IReadOnlyList<SyncCharacter> Characters);

public sealed record PulledDeck(string Name, string Version, byte[]? Ydc, bool Playable);

public sealed record SyncPull(string? Active, IReadOnlyList<PulledDeck> Decks);

public sealed record PushChange(string Op, string? Name, string? Base = null, byte[]? Ydc = null, string? BaseActive = null)
{
    public static PushChange Save(string name, string? @base, byte[] ydc) => new("save", name, @base, ydc);

    public static PushChange Delete(string name, string @base) => new("delete", name, @base);

    public static PushChange Active(string name, string? baseActive) => new("active", name, BaseActive: baseActive);
}

public sealed record PushResult(string Op, string? Name, string Outcome, SyncDeckVersion? Deck = null,
                                SyncDeckVersion? Copy = null, string? Active = null, string? Error = null,
                                int? RetryAfter = null, string? Message = null);

public sealed record SyncPush(string? Active, IReadOnlyList<PushResult> Results);

public sealed class SyncApi(HttpClient http, Uri api, TimeProvider? clock = null)
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    public const int SlowDownStep = 5;

    public const int ChangesMost = 80;

    public const int BodyMost = 32768;

    public const int CharactersMost = 4;

    public const int DecksMost = 50;

    public const int DeletedMost = 2000;

    public const int IntervalLeast = 1;

    public const int IntervalMost = 60;

    public const int ExpiresLeast = 60;

    public const int ExpiresMost = 900;

    public const int CodeMost = 16;

    static readonly JsonWriterOptions Writing = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    const int MaxReplySize = 1024 * 1024;

    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public ServerFiles Files { get; } = ServerFiles.For(api);

    public static HttpClient CreateClient()
    {
        var http = new HttpClient(CreateHandler(), disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = MaxReplySize,
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ChaosLauncher", Releases.Current.ToString()));
        return http;
    }

    internal static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false };

    public Task<SyncReply<LinkGrant>> StartAsync(string? label, CancellationToken cancel = default) =>
        SendAsync("api/launcher/start", null, writer =>
        {
            if (label is not null)
                writer.WriteString("label", label);
        }, ReadGrant, cancel);

    public async Task<SyncReply<LinkPoll>> PollAsync(string deviceCode, int interval, CancellationToken cancel = default)
    {
        var reply = await SendAsync("api/launcher/poll", null, writer => writer.WriteString("device_code", deviceCode),
                                    root => ReadPoll(root, interval), cancel);
        return reply.Failure switch
        {
            SyncFailure.RateLimited when reply.Why == "slow_down" =>
                new SyncReply<LinkPoll>(new LinkPoll(PollState.SlowDown, Math.Min(interval + SlowDownStep, IntervalMost))),
            SyncFailure.Refused when reply.Why == "link_denied" => new SyncReply<LinkPoll>(new LinkPoll(PollState.Denied, interval)),
            SyncFailure.Refused when reply.Why == "link_expired" => new SyncReply<LinkPoll>(new LinkPoll(PollState.Expired, interval)),
            SyncFailure.Refused when reply.Why == "too_many_links" =>
                new SyncReply<LinkPoll>(new LinkPoll(PollState.TooManyLinks, interval)),
            _ => reply,
        };
    }

    public Task<SyncReply<SyncState>> StateAsync(string token, CancellationToken cancel = default) =>
        SendAsync("api/sync/state", token, _ => { }, ReadState, cancel);

    public Task<SyncReply<SyncPull>> PullAsync(string token, long character, IReadOnlyCollection<string>? names = null,
                                               CancellationToken cancel = default) =>
        SendAsync("api/sync/pull", token, writer =>
        {
            writer.WriteNumber("character_id", character);
            if (names is not null)
            {
                writer.WriteStartArray("names");
                foreach (string name in names)
                    writer.WriteStringValue(name);
                writer.WriteEndArray();
            }
        }, ReadPull, cancel);

    public Task<SyncReply<SyncPush>> PushAsync(string token, long character, IReadOnlyList<PushChange> changes,
                                               CancellationToken cancel = default)
    {
        if (changes.Count > ChangesMost)
            throw new ArgumentException($"A push holds at most {ChangesMost} changes.", nameof(changes));
        return SendAsync("api/sync/push", token, PushWriter(character, changes), ReadPush, cancel);
    }

    public static int PushSize(long character, IReadOnlyList<PushChange> changes) =>
        Body(PushWriter(character, changes)).Length;

    public static IEnumerable<List<PushChange>> Batches(long character, IReadOnlyList<PushChange> changes)
    {
        var batch = new List<PushChange>();
        foreach (var change in changes)
        {
            batch.Add(change);
            if (batch.Count > 1 && (batch.Count > ChangesMost || PushSize(character, batch) > BodyMost))
            {
                batch.RemoveAt(batch.Count - 1);
                yield return batch;
                batch = [change];
            }
        }
        if (batch.Count > 0)
            yield return batch;
    }

    static Action<Utf8JsonWriter> PushWriter(long character, IReadOnlyList<PushChange> changes) => writer =>
    {
        writer.WriteNumber("character_id", character);
        writer.WriteStartArray("changes");
        foreach (var change in changes)
            WriteChange(writer, change);
        writer.WriteEndArray();
    };

    public async Task<SyncFailure> UnlinkAsync(string token, CancellationToken cancel = default) =>
        (await SendAsync("api/sync/unlink", token, _ => { }, _ => new object(), cancel)).Failure;

    static void WriteChange(Utf8JsonWriter writer, PushChange change)
    {
        writer.WriteStartObject();
        writer.WriteString("op", change.Op);
        writer.WriteString("name", change.Name);
        if (change.Op == "active")
        {
            writer.WriteString("base_active", change.BaseActive);
        }
        else
        {
            writer.WriteString("base", change.Base);
            if (change.Op == "save")
                writer.WriteString("ydc", Convert.ToBase64String(change.Ydc ?? []));
        }
        writer.WriteEndObject();
    }

    async Task<SyncReply<T>> SendAsync<T>(string route, string? token, Action<Utf8JsonWriter> body,
                                          Func<JsonElement, T?> read, CancellationToken cancel) where T : class
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(api, route))
            {
                Content = new ByteArrayContent(Body(body)),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            byte[]? reply = await ReadAsync(response, limit.Token);
            using var json = Parse(reply);
            var root = json?.RootElement;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var value = root is { ValueKind: JsonValueKind.Object } r && Flag(r, "ok") ? read(r) : null;
                return value is null ? new SyncReply<T>(null, SyncFailure.Refused) : new SyncReply<T>(value);
            }
            return Failed<T>(response.StatusCode, root);
        }
        catch (Exception e) when ((e is HttpRequestException or IOException or OperationCanceledException)
                                  && !cancel.IsCancellationRequested)
        {
            return new SyncReply<T>(null, SyncFailure.Unreachable);
        }
        catch (InvalidOperationException)
        {
            return new SyncReply<T>(null, SyncFailure.Refused);
        }
    }

    static byte[] Body(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Writing))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    static async Task<byte[]?> ReadAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var body = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            if (body.Length + read > MaxReplySize)
                return null;
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    static JsonDocument? Parse(byte[]? reply)
    {
        if (reply is null)
            return null;
        try
        {
            return JsonDocument.Parse(reply);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static SyncReply<T> Failed<T>(HttpStatusCode status, JsonElement? root) where T : class
    {
        string? error = root is { ValueKind: JsonValueKind.Object } r ? Text(r, "error") : null;
        int? retry = root is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("retry_after", out var wait)
                     && wait.ValueKind == JsonValueKind.Number && wait.TryGetInt32(out int seconds) ? seconds : null;
        var failure = (int)status switch
        {
            401 when error == "link_ended" => SyncFailure.Ended,
            403 when error == "launcher_outdated" => SyncFailure.Outdated,
            404 when error == "no_character" => SyncFailure.NoCharacter,
            404 => SyncFailure.Off,
            413 => SyncFailure.TooLarge,
            429 => SyncFailure.RateLimited,
            503 => SyncFailure.Busy,
            >= 500 => SyncFailure.Unreachable,
            _ => SyncFailure.Refused,
        };
        string? why = failure == SyncFailure.Ended && root is { ValueKind: JsonValueKind.Object } e ? Text(e, "why") : error;
        return new SyncReply<T>(null, failure, why, retry);
    }

    static LinkGrant? ReadGrant(JsonElement root) =>
        Text(root, "device_code") is { } device
        && Text(root, "user_code") is { Length: > 0 and <= CodeMost } user && user.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? new LinkGrant(device, user, Math.Clamp(Number(root, "expires_in") ?? 600, ExpiresLeast, ExpiresMost),
                            Math.Clamp(Number(root, "interval") ?? 5, IntervalLeast, IntervalMost),
                            Uri.TryCreate(Text(root, "verify_url"), UriKind.Absolute, out var page)
                            && (page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp) ? page : null)
            : null;

    static LinkPoll? ReadPoll(JsonElement root, int interval) => Text(root, "state") switch
    {
        "pending" => new LinkPoll(PollState.Pending, Math.Clamp(Number(root, "interval") ?? interval, IntervalLeast, IntervalMost)),
        "linked" when Text(root, "token") is { } token =>
            new LinkPoll(PollState.Linked, interval, token,
                         root.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.Object ? Text(link, "label") : null),
        _ => null,
    };

    static SyncState? ReadState(JsonElement root)
    {
        if (!root.TryGetProperty("characters", out var list) || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() > CharactersMost)
            return null;
        var characters = new List<SyncCharacter>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Long(item, "id") is not { } id)
                return null;
            string hex = Text(item, "name_hex") ?? "";
            bool odd = hex.Length == 0 || !IsFlag(item, "folder_ok") || !IsTextOrNull(item, "active");
            var decks = new List<SyncDeckVersion>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("decks", out var kept) && kept.ValueKind == JsonValueKind.Array && kept.GetArrayLength() <= DecksMost)
            {
                foreach (var deck in kept.EnumerateArray())
                {
                    if (Version(deck) is { } version && names.Add(version.Name))
                        decks.Add(version);
                    else
                        odd = true;
                }
            }
            else
            {
                odd = true;
            }
            characters.Add(new SyncCharacter(id, hex, Flag(item, "folder_ok"), Text(item, "active"), odd ? [] : decks, odd,
                                            Text(item, "name") is { Length: <= 64 } shown ? shown : null, Born(item, "deleted")));
        }
        string? label = root.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.Object ? Text(link, "label") : null;
        return new SyncState(label, characters);
    }

    // Absent or unreadable counts as not sent at all.
    static HashSet<long>? Born(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > DeletedMost)
            return null;
        var born = new HashSet<long>();
        foreach (var value in list.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
                return null;
            born.Add(number);
        }
        return born;
    }

    static SyncPull? ReadPull(JsonElement root)
    {
        if (!root.TryGetProperty("decks", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > DecksMost)
            return null;
        var decks = new List<PulledDeck>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in list.EnumerateArray())
        {
            if (Version(deck) is not { } version || !IsTextOrNull(deck, "ydc") || !names.Add(version.Name))
                return null;
            byte[]? ydc = null;
            if (Text(deck, "ydc") is { } text)
            {
                try
                {
                    ydc = Convert.FromBase64String(text);
                }
                catch (FormatException)
                {
                }
            }
            decks.Add(new PulledDeck(version.Name, version.Version, ydc, ydc is not null && Flag(deck, "playable")));
        }
        return new SyncPull(Text(root, "active"), decks);
    }

    static SyncPush? ReadPush(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;
        var results = new List<PushResult>();
        foreach (var result in list.EnumerateArray())
        {
            if (result.ValueKind != JsonValueKind.Object || Text(result, "op") is not { } op || Text(result, "outcome") is not { } outcome)
                return null;
            results.Add(new PushResult(op, Text(result, "name"), outcome,
                                       result.TryGetProperty("deck", out var deck) ? Version(deck) : null,
                                       result.TryGetProperty("copy", out var copy) ? Version(copy) : null,
                                       Text(result, "active"), Text(result, "error"), Number(result, "retry_after"),
                                       Plain(Text(result, "message"))));
        }
        return new SyncPush(Text(root, "active"), results);
    }

    static SyncDeckVersion? Version(JsonElement deck) =>
        deck.ValueKind == JsonValueKind.Object && Text(deck, "name") is { } name && ProfileFolder.Syncs(name)
        && Text(deck, "version") is { } version
            ? new SyncDeckVersion(name, version)
            : null;

    public const int MessageMost = 200;

    internal static string? Plain(string? text)
    {
        if (text is null)
            return null;
        string clean = string.Concat(text.Where(c => !char.IsControl(c))).Trim();
        if (clean.Length > MessageMost)
            clean = clean[..MessageMost];
        return clean.Length == 0 ? null : clean;
    }

    static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static int? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : null;

    static long? Long(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) ? n : null;

    static bool IsFlag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    static bool IsTextOrNull(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    static bool Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
