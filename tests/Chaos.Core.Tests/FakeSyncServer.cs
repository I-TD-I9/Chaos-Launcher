using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chaos.Sync;

namespace Chaos.Tests;

sealed class FakeSyncServer : HttpMessageHandler
{
    public sealed class Deck
    {
        public string Name = "";
        public int Born;
        public int Rev;
        public ushort[] Main = [];
        public ushort[] Fusion = [];
        public ushort[] Side = [];
        public ushort DeckId;
        public byte Flags;
        public bool Starter;
        public string Version => $"{Born}.{Rev}";
        public bool HasCards => Main.Length + Fusion.Length + Side.Length > 0;
        public byte[] File => YdcFile.Encode(new YdcDeck(Main, Fusion, Side, DeckId, Flags));
        public bool Same(YdcDeck d) => Main.SequenceEqual(d.Main) && Fusion.SequenceEqual(d.Fusion) && Side.SequenceEqual(d.Side)
                                       && DeckId == d.DeckId && Flags == d.Flags;
    }

    public sealed class Character
    {
        public long Id;
        public string NameHex = "";
        public bool FolderOk = true;
        public string? Active;
        public List<Deck> Decks = [];
        public List<int> Trash = [];
        public bool SendDeleted = true;
        public Deck? Find(string name) => Decks.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

        // A deck deleted on purpose: gone, and its number is in the list of deletes.
        public void Erase(string name)
        {
            var deck = Find(name)!;
            Decks.Remove(deck);
            Trash.Add(deck.Born);
        }
    }

    public const string Token = "linktoken_abcdefghijklmnopqrstuvwxyz012345";
    public const int DecksMost = 50;

    public List<Character> Characters { get; } = [];
    // Pulls, pushes and states. The routes about the secret are in Asked.
    public List<string> Routes { get; } = [];
    public List<string> Asked { get; } = [];
    public string LoginWord { get; set; } = "linked";
    public string? DeleteRefusal { get; set; }
    // Any secret is taken, except the ones in Ended.
    public bool AnySecret { get; set; }
    public HashSet<string> Ended { get; } = [];
    public string Ticket { get; set; } = "1." + new string('t', 43);
    public List<JsonObject> Pushes { get; } = [];
    public int ChangesLeft { get; set; } = int.MaxValue;
    public int BodyMost { get; set; } = 32768;
    public (HttpStatusCode Status, string Body)? Answer { get; set; }
    public Func<string, CancellationToken, Task>? Wait { get; set; }
    public Action<string, JsonObject>? Tamper { get; set; }
    public bool LoseReply { get; set; }
    int born = 100;

    public Character Add(long id, string name, params Deck[] decks)
    {
        var character = new Character { Id = id, NameHex = Convert.ToHexStringLower(Encoding.ASCII.GetBytes(name)), Decks = [.. decks] };
        foreach (var deck in decks)
            if (deck.Born == 0)
                (deck.Born, deck.Rev) = (++born, 1);
        Characters.Add(character);
        return character;
    }

    public static Deck Make(string name, int main, ushort first = 0x100, bool starter = false) => new()
    {
        Name = name,
        Main = [.. Enumerable.Range(first, main).Select(n => (ushort)n)],
        Starter = starter,
    };

    static bool Playable(Deck deck) => deck.Main.Length is >= 40 and <= 80;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        string path = request.RequestUri!.AbsolutePath;
        lock (Routes)
            (path is "/api/sync/login" or "/api/sync/ticket" or "/api/sync/unlink" ? Asked : Routes).Add(path);
        if (Wait is { } wait)
            await wait(path, cancel);
        if (Answer is { } answer)
            return Reply(answer.Status, answer.Body);
        string? bearer = request.Headers.Authorization?.ToString();
        if (bearer != "Bearer " + Token && !(AnySecret && bearer is { } text && text.StartsWith("Bearer ") && !Ended.Contains(text[7..])))
            return Reply(HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""");
        byte[] bytes = await request.Content!.ReadAsByteArrayAsync(cancel);
        if (bytes.Length > BodyMost)
            return Reply(HttpStatusCode.RequestEntityTooLarge, """{"ok": false, "error": "bad_request", "message": "The request body is too large."}""");
        var body = JsonNode.Parse(bytes)!.AsObject();
        JsonObject reply = path switch
        {
            "/api/sync/login" => new JsonObject { ["ok"] = true, ["login"] = LoginWord },
            "/api/sync/ticket" => new JsonObject { ["ok"] = true, ["ticket"] = Ticket },
            "/api/sync/unlink" => new JsonObject { ["ok"] = true },
            "/api/sync/state" => State(),
            "/api/sync/pull" => Pull(body),
            "/api/sync/push" => Push(body),
            _ => throw new InvalidOperationException(path),
        };
        Tamper?.Invoke(path, reply);
        if (LoseReply && path == "/api/sync/push")
        {
            LoseReply = false;
            throw new HttpRequestException();
        }
        return Reply(HttpStatusCode.OK, reply.ToJsonString());

    }

    static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    static JsonObject Entry(Deck deck) => new() { ["name"] = deck.Name, ["rev"] = deck.Rev, ["version"] = deck.Version };

    JsonObject State() => new()
    {
        ["ok"] = true,
        ["link"] = new JsonObject { ["id"] = 12, ["created"] = "2026-12-05T10:00:05Z" },
        ["characters"] = new JsonArray([.. Characters.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["slot"] = 0, ["name"] = Encoding.ASCII.GetString(Convert.FromHexString(c.NameHex)), ["name_hex"] = c.NameHex, ["folder_ok"] = c.FolderOk,
            ["starter_owed"] = false, ["active"] = c.Active,
            ["decks"] = new JsonArray([.. c.Decks.Select(d => (JsonNode)Entry(d))]),
            ["deleted"] = c.SendDeleted ? new JsonArray([.. c.Trash.Select(born => (JsonNode)born)]) : null,
        })]),
    };

    JsonObject Pull(JsonObject body)
    {
        var character = Characters.Single(c => c.Id == (long)body["character_id"]!);
        return new JsonObject
        {
            ["ok"] = true,
            ["active"] = character.Active,
            ["decks"] = new JsonArray([.. character.Decks.Select(d => (JsonNode)new JsonObject
            {
                ["name"] = d.Name, ["rev"] = d.Rev, ["version"] = d.Version,
                ["ydc"] = d.Main.Length > 80 ? null : Convert.ToBase64String(d.File),
                ["playable"] = d.Main.Length <= 80 && Playable(d), ["problems"] = new JsonArray(), ["warnings"] = new JsonArray(),
            })]),
        };
    }

    JsonObject Push(JsonObject body)
    {
        lock (Pushes)
            Pushes.Add(body);
        var character = Characters.Single(c => c.Id == (long)body["character_id"]!);
        var results = new JsonArray();
        bool limited = false;
        foreach (var node in body["changes"]!.AsArray())
        {
            var change = node!.AsObject();
            string op = (string)change["op"]!;
            string? name = (string?)change["name"];
            if (limited || ChangesLeft-- <= 0)
            {
                limited = true;
                results.Add(Refused(op, name, "rate_limited", new JsonObject { ["retry_after"] = 60 }));
                continue;
            }
            results.Add(op switch
            {
                "save" => Save(character, name!, (string?)change["base"], Convert.FromBase64String((string)change["ydc"]!)),
                "delete" => Delete(character, name!, (string)change["base"]!),
                _ => SetActive(character, name, (string?)change["base_active"]),
            });
        }
        return new JsonObject { ["ok"] = true, ["active"] = character.Active, ["results"] = results };
    }

    static JsonObject Refused(string op, string? name, string error, JsonObject? more = null)
    {
        var result = new JsonObject { ["op"] = op, ["name"] = name, ["outcome"] = "refused", ["error"] = error, ["message"] = "..." };
        foreach (var (key, value) in more ?? [])
            result[key] = value?.DeepClone();
        return result;
    }

    JsonObject Saved(string outcome, string name, Deck deck, Deck? copy = null, bool fresh = false)
    {
        var result = new JsonObject { ["op"] = "save", ["name"] = name, ["outcome"] = outcome, ["deck"] = Entry(deck) };
        if (outcome == "saved")
            result["new"] = fresh;
        if (copy is not null)
            result["copy"] = Entry(copy);
        return result;
    }

    Deck Write(Character character, string name, YdcDeck pushed, Deck? over)
    {
        var deck = over ?? new Deck { Name = name, Born = ++born, Rev = 0 };
        if (over is null)
            character.Decks.Add(deck);
        (deck.Main, deck.Fusion, deck.Side, deck.DeckId, deck.Flags) = (pushed.Main, pushed.Fusion, pushed.Side, pushed.DeckId, pushed.Flags);
        deck.Rev++;
        deck.Starter = false;
        return deck;
    }

    JsonObject Save(Character character, string name, string? @base, byte[] file)
    {
        if (!ProfileFolder.Syncs(name))
            return Refused("save", name, "deck_name_invalid");
        if (YdcFile.Decode(file, out var problem) is not { } pushed)
            return Refused("save", name, problem == YdcProblem.Header ? "ydc_header" : problem == YdcProblem.TooBig ? "ydc_too_big" : "ydc_malformed");
        if (pushed.Main.Concat(pushed.Fusion).Concat(pushed.Side).Any(card => card >= 0xFA0))
            return Refused("save", name, "ydc_unknown_card");
        var stored = character.Find(name);
        if (stored is not null && stored.Same(pushed))
            return Saved("same", name, stored);
        if (stored is null || @base == stored.Version)
        {
            if (stored is null && character.Decks.Count >= DecksMost)
                return Refused("save", name, "too_many_decks");
            return Saved("saved", name, Write(character, name, pushed, stored), fresh: stored is null);
        }
        bool pushedCards = pushed.Main.Length + pushed.Fusion.Length + pushed.Side.Length > 0;
        if (!pushedCards && stored.HasCards)
            return Saved("kept_server", name, stored);
        if (!stored.HasCards || stored.Starter)
            return Saved("saved", name, Write(character, name, pushed, stored));
        for (int n = 2; n <= 9; n++)
            if (character.Find($"{name[..Math.Min(6, name.Length)]}~{n}") is { } copy && copy.Same(pushed))
                return Saved("kept_both", name, stored, copy);
        for (int n = 2; n <= 9; n++)
        {
            string copyName = $"{name[..Math.Min(6, name.Length)]}~{n}";
            if (character.Find(copyName) is null)
            {
                if (character.Decks.Count >= DecksMost)
                    return Refused("save", name, "too_many_decks");
                return Saved("kept_both", name, stored, Write(character, copyName, pushed, null));
            }
        }
        return Refused("save", name, "no_room");
    }

    JsonObject Delete(Character character, string name, string @base)
    {
        if (DeleteRefusal is { } error)
            return Refused("delete", name, error);
        var stored = character.Find(name);
        if (stored is null)
            return new JsonObject { ["op"] = "delete", ["name"] = name, ["outcome"] = "gone" };
        if (stored.Version != @base)
            return new JsonObject { ["op"] = "delete", ["name"] = name, ["outcome"] = "conflict", ["deck"] = Entry(stored) };
        character.Decks.Remove(stored);
        character.Trash.Add(stored.Born);
        if (string.Equals(character.Active, name, StringComparison.OrdinalIgnoreCase))
            character.Active = null;
        return new JsonObject { ["op"] = "delete", ["name"] = name, ["outcome"] = "deleted", ["active"] = character.Active };
    }

    JsonObject SetActive(Character character, string? name, string? baseActive)
    {
        if (name is null)
            return Refused("active", name, "active_required");
        if (!string.Equals(character.Active ?? "", baseActive ?? "", StringComparison.OrdinalIgnoreCase)
            || (character.Active is null) != (baseActive is null))
            return new JsonObject { ["op"] = "active", ["name"] = name, ["outcome"] = "conflict", ["active"] = character.Active };
        if (character.Find(name) is not { } deck)
            return Refused("active", name, "deck_not_found");
        if (!Playable(deck))
            return Refused("active", name, "deck_not_playable", new JsonObject { ["problems"] = new JsonArray() });
        character.Active = deck.Name;
        return new JsonObject { ["op"] = "active", ["name"] = name, ["outcome"] = "set", ["active"] = character.Active };
    }

    public static JsonElement Json(JsonObject body) => JsonDocument.Parse(body.ToJsonString()).RootElement;
}
