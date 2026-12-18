using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chaos.Sync;

public sealed class DeckRecord
{
    public string Version { get; set; } = "";

    public string Hash { get; set; } = "";

    public DateTimeOffset? Mtime { get; set; }

    public string? Ack { get; set; }

    public string? Sent { get; set; }
}

public sealed class SessionRecord
{
    public bool Open { get; set; }
}

public sealed class CharacterRecord
{
    public string Folder { get; set; } = "";

    public string? NameHex { get; set; }

    public bool? Bound { get; set; }

    public bool ActiveSeen { get; set; }

    public string? BaseActive { get; set; }

    public string? ConfigSeen { get; set; }

    public string? Root { get; set; }

    public DateTimeOffset? Created { get; set; }

    public DateTimeOffset? Seen { get; set; }

    // When this character last got through a pass whole.
    public DateTimeOffset? Synced { get; set; }

    // This pass found the PC away longer than the server keeps what was deleted.
    [JsonIgnore]
    public bool LongGone { get; set; }

    public Dictionary<string, string> Held { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, DeckRecord> Decks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> Refused { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? RefusedActive { get; set; }

    [JsonIgnore]
    public bool IsBound => Bound ?? true;
}

public sealed class SyncRecord
{
    public const string FileName = "sync.json";

    public static readonly TimeSpan WaitMost = TimeSpan.FromHours(1);

    public const int CharactersMost = 40;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public DateTimeOffset? NotBefore { get; set; }

    public DateTimeOffset? PushNotBefore { get; set; }

    public string? Root { get; set; }

    public DateTimeOffset? Passed { get; set; }

    // The characters' names at the last good pass. Null: not known to be linked.
    public List<string>? Names { get; set; }

    // The lines of a start or an exit pass that were not seen yet.
    public List<string>? Lines { get; set; }

    public SessionRecord Session { get; set; } = new();

    public Dictionary<string, CharacterRecord> Characters { get; set; } = [];

    public CharacterRecord? Of(long id) => Characters.GetValueOrDefault(Key(id));

    public CharacterRecord Start(long id, string folder, string? nameHex = null, string? root = null) =>
        Characters[Key(id)] = new CharacterRecord { Folder = folder, NameHex = nameHex, Bound = true, Root = root };

    public void Forget(long id) => Characters.Remove(Key(id));

    static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static SyncRecord Load(string folder, DateTimeOffset now, string fileName = FileName)
    {
        var record = Load(folder, fileName);
        if (record.NotBefore > now + WaitMost)
            record.NotBefore = null;
        if (record.PushNotBefore > now + WaitMost)
            record.PushNotBefore = null;
        return record;
    }

    public static SyncRecord Load(string folder, string fileName = FileName)
    {
        SyncRecord? record = null;
        try
        {
            record = JsonSerializer.Deserialize<SyncRecord>(File.ReadAllText(Path.Combine(folder, fileName)), Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        record ??= new SyncRecord();
        record.Characters ??= [];
        record.Session ??= new SessionRecord();
        record.Names = record.Names?.OfType<string>().Take(SyncApi.CharactersMost).ToList();
        record.Lines = record.Lines?.OfType<string>().Take(Messages.LinesMost).ToList() is { Count: > 0 } lines ? lines : null;
        foreach (var (key, character) in record.Characters.ToList())
        {
            if (character is null)
            {
                record.Characters.Remove(key);
                continue;
            }
            var decks = new Dictionary<string, DeckRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, deck) in character.Decks ?? [])
                if (deck is not null)
                    decks[name] = deck;
            character.Decks = decks;
            var refused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, hash) in character.Refused ?? [])
                refused[name] = hash;
            character.Refused = refused;
            var held = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, hash) in character.Held ?? [])
                held[name] = hash;
            character.Held = held;
        }
        return record;
    }

    public void Save(string folder, string fileName = FileName)
    {
        Directory.CreateDirectory(folder);
        LauncherFiles.Replace(Path.Combine(folder, fileName), JsonSerializer.SerializeToUtf8Bytes(this, Json));
    }
}
