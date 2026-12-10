using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chaos.Sync;

public sealed class DeckRecord
{
    public string Version { get; set; } = "";

    public string Hash { get; set; } = "";
}

public sealed class CharacterRecord
{
    public string Folder { get; set; } = "";

    public bool ActiveSeen { get; set; }

    public string? BaseActive { get; set; }

    public Dictionary<string, DeckRecord> Decks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> Refused { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? RefusedActive { get; set; }
}

public sealed class SyncRecord
{
    public const string FileName = "sync.json";

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string? Label { get; set; }

    public DateTimeOffset? NotBefore { get; set; }

    public DateTimeOffset? PushNotBefore { get; set; }

    public Dictionary<string, CharacterRecord> Characters { get; set; } = [];

    public CharacterRecord? Of(long id) => Characters.GetValueOrDefault(Key(id));

    public CharacterRecord Start(long id, string folder) => Characters[Key(id)] = new CharacterRecord { Folder = folder };

    public void Forget(long id) => Characters.Remove(Key(id));

    static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static SyncRecord Load(string folder)
    {
        SyncRecord? record = null;
        try
        {
            record = JsonSerializer.Deserialize<SyncRecord>(File.ReadAllText(Path.Combine(folder, FileName)), Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        record ??= new SyncRecord();
        record.Characters ??= [];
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
        }
        return record;
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        LauncherFiles.Replace(Path.Combine(folder, FileName), JsonSerializer.SerializeToUtf8Bytes(this, Json));
    }
}
