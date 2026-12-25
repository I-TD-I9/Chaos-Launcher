using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Chaos.Game;

/// <summary>Result of writing the card names and texts.</summary>
public enum CardTextsOutcome
{
    Written,
    None,
    Unwritable,
}

/// <summary>The client's card names and texts, with the ones it lacks.</summary>
public static class CardTexts
{
    // Comes with the card pictures.
    internal const string FileName = @"data\card\cardtexts.txt";
    internal const string Head = "cardtexts\t1";

    // The names printed on some cards' pictures, over the client's own.
    internal const string RenamesFileName = @"data\card\cardnames.txt";
    internal const string RenamesHead = "cardnames\t1";

    internal const string NumberEntry = @"data\bin\CARD_ID.bin";

    internal const int Records = 2351;
    internal const int Slots = 4096;
    internal const int RecordLength = 64;
    internal const int LongestText = 1023;
    internal const int Slot = 1024;
    internal const ushort Number = 1258;

    const string Break = "<BR>";

    internal static readonly IReadOnlyList<string> Languages = ["ENG", "GER", "FRA", "ITA", "SPA"];

    // Konami's own name for the card, for when there is no file.
    internal static readonly IReadOnlyList<Row> Names =
    [
        new("ENG", Slot, null, "Mask of Will and Testimony", ""),
        new("GER", Slot, null, "Maske des Willens und Zeugnisses", ""),
        new("FRA", Slot, null, "Masque de Volont\u00e9 et de Jugement", ""),
        new("ITA", Slot, null, "Maschera della Volont\u00e0 e della Prova", ""),
        new("SPA", Slot, null, "M\u00e1scara de Voluntad y Testimonio", ""),
    ];

    // Read from bc ahead of merge.dat.
    public static IEnumerable<string> Entries =>
        Languages.SelectMany(language => new[] { "Name", "Sort", "Desc", "Indx" }.Select(table => Entry(table, language)));

    internal static string Entry(string table, string language) => $@"data\bin\CARD_{table}{language}.bin";

    // One char per byte.
    internal sealed record Row(string Language, int Slot, int? Rank, string Name, string Text);

    internal sealed record Tables(byte[]? Names, byte[]? Order, byte[]? Texts, byte[]? Index)
    {
        public static readonly Tables None = new(null, null, null, null);
    }

    public static CardTextsOutcome Write(string folder, string gameFolder)
    {
        var outcome = CardTextsOutcome.None;
        try
        {
            if (Linked(folder))
                return CardTextsOutcome.Unwritable;
            IReadOnlyList<Row>? Rows(string name, string head) =>
                LauncherFiles.ReadShared(Path.Combine(folder, name)) is { } file ? Parse(file, head) : null;

            var rows = Rows(FileName, Head) ?? Names;
            var renames = Rows(RenamesFileName, RenamesHead) ?? [];
            var own = Archives(gameFolder) is { } archives ? GameArchive.Read(archives, [.. Entries.Union(CardSlots.Entries)]) : [];
            var built = Languages.ToDictionary(language => language, language => Build(language, rows, own, renames));
            var cards = LauncherFiles.ReadShared(Path.Combine(folder, CardSlots.FileName)) is { } list ? CardSlots.Parse(list) : [];
            var slots = CardSlots.Build(cards, own, built);
            foreach (var language in CardSlots.Languages)
            {
                try
                {
                    var tables = slots?.Languages[language] ?? built.GetValueOrDefault(language, Tables.None);
                    Place(folder, language, tables);
                    if (tables != Tables.None && outcome == CardTextsOutcome.None)
                        outcome = CardTextsOutcome.Written;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    outcome = CardTextsOutcome.Unwritable;
                }
            }
            CardSlots.Place(folder, outcome == CardTextsOutcome.Unwritable ? null : slots);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return CardTextsOutcome.Unwritable;
        }
        return outcome;
    }

    // Null for a file with anything odd in it.
    internal static IReadOnlyList<Row>? Parse(byte[] file, string head = Head)
    {
        var lines = Encoding.Latin1.GetString(file).Split('\n');
        if (lines.Length < 2 || lines[0] != head || lines[^1].Length > 0)
            return null;
        var rows = new List<Row>(lines.Length);
        var slots = new HashSet<(string, int)>();
        var ranks = new HashSet<(string, int)>();
        foreach (string line in lines[1..^1])
        {
            if (line.Split('\t') is not [var language, var slot, var rank, var name, var text]
                || !Languages.Contains(language)
                || Whole(slot, Records) is not { } at || at == 0 || !slots.Add((language, at))
                || !Plain(name, RecordLength - 1) || text.Length > LongestText || !Plain(text.Replace(Break, ""), LongestText)
                || (rank.Length == 0) != (name.Length == 0) || name.Length + text.Length == 0)
                return null;
            int? place = rank.Length == 0 ? null : Whole(rank, Records - 1);
            if (rank.Length > 0 && (place is not { } given || !ranks.Add((language, given))))
                return null;
            rows.Add(new Row(language, at, place, name, text));
        }
        return rows;
    }

    static int? Whole(string digits, int below) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value < below
        && value.ToString(CultureInfo.InvariantCulture) == digits ? value : null;

    // No markup, control characters or bytes without a character.
    static bool Plain(string value, int longest) =>
        value.Length <= longest && !value.Any(c => c < ' ' || "<>&@\u007f\u0081\u008d\u008f\u0090\u009d".Contains(c));

    internal static Tables Build(string language, IReadOnlyList<Row> rows, IReadOnlyDictionary<string, byte[]> own,
                                 IReadOnlyList<Row>? renames = null)
    {
        byte[]? Own(string table) => own.GetValueOrDefault(Entry(table, language));

        if (!Supported(own))
            return Tables.None;
        var renaming = renames?.Where(row => row.Language == language).ToList() ?? [];
        var named = rows.Where(row => row.Language == language && row.Name.Length > 0).ToList();
        var renamed = renaming.Where(row => row.Name.Length > 0).ToList();
        var ranked = named.Where(row => row.Rank is not null).ToList();
        // One text a slot, a renaming one first.
        var worded = renaming.Concat(rows.Where(row => row.Language == language))
            .Where(row => row.Text.Length > 0).DistinctBy(row => row.Slot).ToList();
        bool naming = named.Count + renamed.Count > 0, ranking = ranked.Count + renamed.Count > 0;
        var names = naming ? FillNames(Own("Name"), named, renamed) : null;
        // The new names' ranks count the others in.
        var order = ranking ? Rank(Rank(Own("Sort"), ranked), renamed) : null;
        var (texts, index) = worded.Count == 0 ? (null, null) : AddTexts(Own("Desc"), Own("Indx"), worded);
        // All of them or none.
        if (naming && names is null || ranking && order is null || worded.Count > 0 && texts is null
            || new[] { names, order, texts, index }.Any(table => table.AsSpan().StartsWith("YPK1"u8)))
            return Tables.None;
        return names is null && texts is null ? Tables.None : new Tables(names, order, texts, index);
    }

    internal static bool Supported(IReadOnlyDictionary<string, byte[]> own) =>
        own.GetValueOrDefault(NumberEntry) is { Length: Records * 2 } numbers
        && BinaryPrimitives.ReadUInt16LittleEndian(numbers.AsSpan(Slot * 2)) == Number;

    // Fills empty records only, then puts in the new names.
    static byte[]? FillNames(byte[]? names, List<Row> rows, List<Row> renamed)
    {
        if (names is not { Length: Records * RecordLength })
            return null;
        var filled = (byte[])names.Clone();
        foreach (var row in rows)
        {
            var record = filled.AsSpan(row.Slot * RecordLength, RecordLength);
            if (record.ContainsAnyExcept((byte)0))
                return null;
            Encoding.Latin1.GetBytes(row.Name, record);
        }
        foreach (var row in renamed)
        {
            var record = filled.AsSpan(row.Slot * RecordLength, RecordLength);
            record.Clear();
            Encoding.Latin1.GetBytes(row.Name, record);
        }
        return filled;
    }

    // The others keep their order.
    static byte[]? Rank(byte[]? order, List<Row> rows)
    {
        if (order is not { Length: Slots * 2 })
            return null;
        var slots = new int[Records - 1];
        for (int slot = 1; slot < Records; slot++)
        {
            int rank = BinaryPrimitives.ReadUInt16LittleEndian(order.AsSpan(slot * 2));
            if (rank >= slots.Length || slots[rank] != 0)
                return null;
            slots[rank] = slot;
        }
        var given = rows.ToDictionary(row => row.Slot, row => row.Rank!.Value);
        var taken = given.Values.ToHashSet();
        var ranked = (byte[])order.Clone();
        int next = 0;
        foreach (int slot in slots)
        {
            if (!given.TryGetValue(slot, out int rank))
            {
                while (taken.Contains(next))
                    next++;
                rank = next++;
            }
            BinaryPrimitives.WriteUInt16LittleEndian(ranked.AsSpan(slot * 2), (ushort)rank);
        }
        return ranked;
    }

    // Added at the end, so the client's own index still fits.
    static (byte[]? Texts, byte[]? Index) AddTexts(byte[]? texts, byte[]? index, List<Row> rows)
    {
        if (texts is not [.., 0] || index is not { Length: Slots * 4 })
            return (null, null);
        var added = new MemoryStream();
        added.Write(texts);
        var offsets = (byte[])index.Clone();
        foreach (var row in rows)
        {
            var offset = offsets.AsSpan(row.Slot * 4, 4);
            uint at = BinaryPrimitives.ReadUInt32LittleEndian(offset);
            if (at >= texts.Length)
                return (null, null);
            BinaryPrimitives.WriteUInt32LittleEndian(offset, (uint)added.Length);
            added.Write(Encoding.Latin1.GetBytes(row.Text));
            added.WriteByte(0);
        }
        return (added.ToArray(), offsets);
    }

    static void Place(string folder, string language, Tables tables)
    {
        string At(string table) => Path.Combine(folder, Entry(table, language));

        // Neither of ours while the texts change.
        if (LauncherFiles.ReadShared(At("Desc")) is not { } texts || !texts.AsSpan().SequenceEqual(tables.Texts))
        {
            Put(At("Indx"), null);
            Put(At("Desc"), null);
        }
        Put(At("Desc"), tables.Texts);
        Put(At("Indx"), tables.Index);
        Put(At("Name"), tables.Names);
        Put(At("Sort"), tables.Order);
    }

    internal static void Put(string path, byte[]? bytes)
    {
        if (bytes is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LauncherFiles.Replace(path, bytes);
        }
        else if (File.Exists(path))
        {
            // The client reads its own then.
            File.Delete(path);
        }
    }

    // Null if the client may read archives not seen here.
    static List<string>? Archives(string gameFolder)
    {
        var kept = GameArchive.InFolder(gameFolder);
        try
        {
            string list = Path.Combine(gameFolder, GameFolder.PatchList);
            return !File.Exists(list) || GameFolder.Archives(File.ReadAllBytes(list)).Count == kept.Count ? kept : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static bool Linked(string folder) =>
        new[] { folder, Path.Combine(folder, "data"), Path.Combine(folder, "data", "bin") }
            .Select(path => new DirectoryInfo(path))
            .Any(dir => dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint));
}
