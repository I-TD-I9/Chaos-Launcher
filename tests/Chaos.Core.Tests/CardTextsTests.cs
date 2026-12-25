using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Chaos.Game;
using Xunit.Abstractions;

namespace Chaos.Tests;

public sealed class CardTextsTests(ITestOutputHelper output) : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-texts-" + Guid.NewGuid().ToString("N"));

    string Bc => Path.Combine(root, "bc");
    string Game => Path.Combine(root, "game");
    string Outside => Path.Combine(root, "outside");

    string At(string table, string language) => Path.Combine(Bc, CardTexts.Entry(table, language));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    // Name bytes and table hashes, from a real install.
    sealed record Pin(string Code, string Bytes, string InputSha, string OutputSha);

    static readonly Pin[] Pins =
    [
        new("ENG", "4D 61 73 6B 20 6F 66 20 57 69 6C 6C 20 61 6E 64 20 54 65 73 74 69 6D 6F 6E 79",
            "993f3019649cb5d9f4c0963b918459bf1600b922d7236d59985f74c6e05850f3",
            "8b111526b87cbc506cb433c2edc1a418ea927f10b36c47392e590adac3a1a82a"),
        new("GER", "4D 61 73 6B 65 20 64 65 73 20 57 69 6C 6C 65 6E 73 20 75 6E 64 20 5A 65 75 67 6E 69 73 73 65 73",
            "99c4ffebd3a31f10e7a72b9667bdb4efdb9a9cca208add66450a187c89da5061",
            "8906eb84f5c8d48f5b9b5f578498b88edc5b789689f682fb4959e8435fc3d478"),
        new("FRA", "4D 61 73 71 75 65 20 64 65 20 56 6F 6C 6F 6E 74 E9 20 65 74 20 64 65 20 4A 75 67 65 6D 65 6E 74",
            "b72f05c3acb5a1365b1f52d4f4958b465a718b2d2d7423fcf1d92d310928a5c9",
            "2ed748848c244e0a1860dd456b1f6248ee2f88f6c63e0ca97790b46d53db2709"),
        new("ITA", "4D 61 73 63 68 65 72 61 20 64 65 6C 6C 61 20 56 6F 6C 6F 6E 74 E0 20 65 20 64 65 6C 6C 61 20 50 72 6F 76 61",
            "7c7fcf79e3e8070e8d0d2c0abb6a1c0a5092b0dc1c3bb707ed0da244dcdb1008",
            "b9d737735c605ff6021157144472f0619c3bcf4cebf5849e0f055e642a490144"),
        new("SPA", "4D E1 73 63 61 72 61 20 64 65 20 56 6F 6C 75 6E 74 61 64 20 79 20 54 65 73 74 69 6D 6F 6E 69 6F",
            "b4aaba6a300690603149f3f0ad670b5718e9447d60bf19b6187da279c72fb2c0",
            "0ea2ab4ea31d3cee254810daaadbc1f9601cf8eacee7a6f9bec283d63bfe9b4f"),
    ];

    // The made-up tables lack these, and the file leaves 40 out.
    static readonly int[] Nameless = [30, 40, 1024];
    static readonly int[] Textless = [0, 30, 50, 1024];

    const string Good =
        "cardtexts\t1\n" +
        "ENG\t30\t2349\tThe New Card\tIts text.<BR>- More of it.\n" +
        "ENG\t50\t\t\tA text only, 100%.\n" +
        "ENG\t1024\t1\tThe Mask\tThe mask's text.\n" +
        "SPA\t30\t7\tM\u00e1scara\t\n";

    static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    static byte[] Names()
    {
        var table = new byte[CardTexts.Records * CardTexts.RecordLength];
        for (int slot = 1; slot < CardTexts.Records; slot++)
            if (!Nameless.Contains(slot))
                Encoding.ASCII.GetBytes($"Card {slot}", table.AsSpan(slot * CardTexts.RecordLength));
        return table;
    }

    // The nameless first, the others from the last slot down.
    static int[] Ranked() =>
        [.. Nameless, .. Enumerable.Range(1, CardTexts.Records - 1).Reverse().Where(slot => !Nameless.Contains(slot))];

    static byte[] Order()
    {
        var table = new byte[CardTexts.Slots * 2];
        var slots = Ranked();
        for (int rank = 0; rank < slots.Length; rank++)
            BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(slots[rank] * 2), (ushort)rank);
        return table;
    }

    static (byte[] Texts, byte[] Index) Texts()
    {
        var texts = new MemoryStream();
        var index = new byte[CardTexts.Slots * 4];
        for (int slot = 0; slot < CardTexts.Records; slot++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(slot * 4), (uint)texts.Length);
            if (!Textless.Contains(slot))
                texts.Write(Bytes($"Text {slot}"));
            texts.WriteByte(0);
        }
        return (texts.ToArray(), index);
    }

    static byte[] Numbers(ushort number = CardTexts.Number)
    {
        var table = new byte[CardTexts.Records * 2];
        for (int slot = 0; slot < CardTexts.Records; slot++)
            BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(slot * 2), (ushort)(slot + 234));
        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(CardTexts.Slot * 2), number);
        return table;
    }

    static Dictionary<string, byte[]> Tables()
    {
        var tables = new Dictionary<string, byte[]> { [CardTexts.NumberEntry] = Numbers() };
        var (texts, index) = Texts();
        foreach (string language in CardTexts.Languages)
        {
            tables[CardTexts.Entry("Name", language)] = Names();
            tables[CardTexts.Entry("Sort", language)] = Order();
            tables[CardTexts.Entry("Desc", language)] = texts;
            tables[CardTexts.Entry("Indx", language)] = index;
        }
        return tables;
    }

    static byte[] Named()
    {
        var table = Names();
        Encoding.ASCII.GetBytes("Other", table.AsSpan(CardTexts.Slot * CardTexts.RecordLength));
        return table;
    }

    // Reads a record like the client.
    static string NameLikeClient(byte[] table, int slot)
    {
        var record = table.AsSpan((slot & 0xFFFF) * 64, 64);
        return Encoding.Latin1.GetString(record[..record.IndexOf((byte)0)]);
    }

    static string TextLikeClient(byte[] texts, byte[] index, int slot)
    {
        var rest = texts.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(index.AsSpan(slot * 4)));
        return Encoding.Latin1.GetString(rest[..rest.IndexOf((byte)0)]);
    }

    static int[] SlotsByRank(byte[] order) =>
        [.. Enumerable.Range(1, CardTexts.Records - 1).OrderBy(slot => BinaryPrimitives.ReadUInt16LittleEndian(order.AsSpan(slot * 2)))];

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    static void Archive(string path, Dictionary<string, byte[]> tables) =>
        GameArchiveTests.Write(path, [.. tables.Select(table => GameArchiveTests.Stored.Raw(table.Key, table.Value))]);

    void Install(Dictionary<string, byte[]>? tables = null, string patch = "merge.dat\r\n")
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game, "patch.txt"), patch);
        Archive(Path.Combine(Game, "merge.dat"), tables ?? Tables());
    }

    void Put(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    void PutFile(string text = Good) => Put(Path.Combine(Bc, CardTexts.FileName), Bytes(text));

    // New names for a slot the client names and for one the file names, and texts over both kinds.
    const string Newer =
        "cardnames\t1\n" +
        "ENG\t7\t0\tAaa Renamed\t\n" +
        "ENG\t30\t1\tNewer Still\t\n" +
        "ENG\t50\t\t\tNames \"Aaa Renamed\".\n" +
        "ENG\t60\t\t\tA new text.\n";

    void PutNewer(string text = Newer) => Put(Path.Combine(Bc, CardTexts.RenamesFileName), Bytes(text));

    static IReadOnlyList<CardTexts.Row> Renames() => CardTexts.Parse(Bytes(Newer), CardTexts.RenamesHead)!;

    // Everything in bc but the files.
    string[] Written() =>
        [.. (Directory.Exists(Bc) ? Directory.GetFiles(Bc, "*", SearchOption.AllDirectories) : [])
            .Select(path => Path.GetRelativePath(Bc, path))
            .Where(path => path != CardTexts.FileName && path != CardTexts.RenamesFileName).Order(StringComparer.Ordinal)];

    static string[] Sorted(params string[] entries) => [.. entries.Order(StringComparer.Ordinal)];

    static string[] NameTables => Sorted([.. CardTexts.Languages.Select(language => CardTexts.Entry("Name", language))]);

    [Fact]
    public void EntriesAreTheClients()
    {
        Assert.Equal(["ENG", "GER", "FRA", "ITA", "SPA"], CardTexts.Languages);
        Assert.Equal(20, CardTexts.Entries.Distinct().Count());
        Assert.Equal(
            [@"data\bin\CARD_NameENG.bin", @"data\bin\CARD_SortENG.bin", @"data\bin\CARD_DescENG.bin", @"data\bin\CARD_IndxENG.bin",
             @"data\bin\CARD_NameGER.bin"],
            CardTexts.Entries.Take(5));
    }

    [Fact]
    public void NamesAreKonamis()
    {
        Assert.Equal(CardTexts.Languages, CardTexts.Names.Select(row => row.Language));
        foreach (var pin in Pins)
        {
            var row = CardTexts.Names.Single(row => row.Language == pin.Code);
            Assert.Equal((CardTexts.Slot, null, ""), (row.Slot, row.Rank, row.Text));
            // Accented letters are single bytes.
            Assert.Equal(pin.Bytes.Replace(" ", ""), Convert.ToHexString(Bytes(row.Name)));
            Assert.True(row.Name.Length < CardTexts.RecordLength);
        }
    }

    [Fact]
    public void ReadsFile()
    {
        CardTexts.Row[] expected =
        [
            new("ENG", 30, 2349, "The New Card", "Its text.<BR>- More of it."),
            new("ENG", 50, null, "", "A text only, 100%."),
            new("ENG", 1024, 1, "The Mask", "The mask's text."),
            new("SPA", 30, 7, "M\u00e1scara", ""),
        ];
        Assert.Equal(expected, CardTexts.Parse(Bytes(Good)));
        Assert.Equal([], CardTexts.Parse(Bytes("cardtexts\t1\n"))!);
        var longest = CardTexts.Parse(Bytes($"cardtexts\t1\nENG\t2350\t0\t{new string('n', 63)}\t{new string('t', 1023)}\n"));
        Assert.Equal((63, 1023), (longest![0].Name.Length, longest[0].Text.Length));
        // Each language has its own slots and ranks.
        Assert.Equal(2, CardTexts.Parse(Bytes("cardtexts\t1\nENG\t30\t7\tName\t\nSPA\t30\t7\tNombre\t\n"))!.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("cardtexts\t1")]
    [InlineData("cardtexts\t2\nENG\t30\t7\tName\tText\n")]
    [InlineData("\u00ef\u00bb\u00bfcardtexts\t1\nENG\t30\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\r\nENG\t30\t7\tName\tText\r\n")]
    [InlineData("ENG\t30\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText")]
    [InlineData("cardtexts\t1\n\n")]
    [InlineData("cardtexts\t1\nKOR\t30\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\neng\t30\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t0\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t2351\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t030\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t+30\t7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t2350\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t-1\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t 7\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t\tName\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\t\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t\t\t\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText\t\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName<BR>\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\t<B>Text\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText & more\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\t@2Name\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText\u0000\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText\u0081\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText\nENG\t30\t8\tOther\tText\n")]
    [InlineData("cardtexts\t1\nENG\t30\t7\tName\tText\nENG\t40\t7\tOther\tText\n")]
    public void OddFileIsLeftOut(string text) => Assert.Null(CardTexts.Parse(Bytes(text)));

    [Fact]
    public void TooLongIsLeftOut()
    {
        Assert.Null(CardTexts.Parse(Bytes($"cardtexts\t1\nENG\t30\t7\t{new string('n', 64)}\tText\n")));
        Assert.Null(CardTexts.Parse(Bytes($"cardtexts\t1\nENG\t30\t7\tName\t{new string('t', 1024)}\n")));
        Assert.Null(CardTexts.Parse(Bytes($"cardtexts\t1\nENG\t30\t7\tName\t{string.Concat(Enumerable.Repeat("<BR>", 256))}\n")));
    }

    [Fact]
    public void FillsWhatIsMissing()
    {
        var own = Tables();
        var before = own.ToDictionary(table => table.Key, table => (byte[])table.Value.Clone());
        var rows = CardTexts.Parse(Bytes(Good))!;
        var built = CardTexts.Build("ENG", rows, own);
        Assert.All(own, table => Assert.Equal(before[table.Key], table.Value));

        var filled = new Dictionary<int, string> { [30] = "The New Card", [1024] = "The Mask" };
        Assert.Equal(150_464, built.Names!.Length);
        for (int slot = 0; slot < CardTexts.Records; slot++)
            Assert.Equal(filled.GetValueOrDefault(slot, NameLikeClient(Names(), slot)), NameLikeClient(built.Names, slot));

        // 40 stays nameless and first, and the others keep their order.
        int[] order = [40, 1024, .. Ranked().Except(Nameless), 30];
        Assert.Equal(order, SlotsByRank(built.Order!));
        Assert.Equal(CardTexts.Slots * 2, built.Order!.Length);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(built.Order));
        Assert.All(built.Order[(CardTexts.Records * 2)..], b => Assert.Equal(0, b));

        var (texts, index) = Texts();
        var added = new Dictionary<int, string>
        {
            [30] = "Its text.<BR>- More of it.",
            [50] = "A text only, 100%.",
            [1024] = "The mask's text.",
        };
        Assert.Equal(texts, built.Texts![..texts.Length]);
        for (int slot = 0; slot < CardTexts.Records; slot++)
        {
            Assert.Equal(added.GetValueOrDefault(slot, TextLikeClient(texts, index, slot)), TextLikeClient(built.Texts, built.Index!, slot));
            // The client's own index reads the new texts too.
            Assert.Equal(TextLikeClient(texts, index, slot), TextLikeClient(built.Texts, index, slot));
        }
        Assert.Equal(index[(CardTexts.Records * 4)..], built.Index![(CardTexts.Records * 4)..]);

        var spanish = CardTexts.Build("SPA", rows, own);
        Assert.Equal("M\u00e1scara", NameLikeClient(spanish.Names!, 30));
        Assert.Equal(30, SlotsByRank(spanish.Order!)[7]);
        Assert.Null(spanish.Texts);
        Assert.Null(spanish.Index);
        Assert.Same(CardTexts.Tables.None, CardTexts.Build("GER", rows, own));
    }

    [Fact]
    public void TakesThePlaceOfAText()
    {
        const string list = "One of these:<BR>\u0095 First.<BR>\u0095 Second.";
        var rows = CardTexts.Parse(Bytes($"cardtexts\t1\nENG\t7\t\t\t{list}\nENG\t50\t\t\tA text.\n"))!;
        var built = CardTexts.Build("ENG", rows, Tables());
        var (texts, index) = Texts();
        var added = new Dictionary<int, string> { [7] = list, [50] = "A text." };
        for (int slot = 0; slot < CardTexts.Records; slot++)
            Assert.Equal(added.GetValueOrDefault(slot, TextLikeClient(texts, index, slot)), TextLikeClient(built.Texts!, built.Index!, slot));
        Assert.Null(built.Names);
        Assert.Null(built.Order);
    }

    [Fact]
    public void EachFileHasItsFirstLine()
    {
        Assert.Equal(4, Renames().Count);
        Assert.Null(CardTexts.Parse(Bytes(Newer)));
        Assert.Null(CardTexts.Parse(Bytes(Good), CardTexts.RenamesHead));
    }

    [Fact]
    public void NewNamesTakeThePlaceOfOthers()
    {
        var built = CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, Tables(), Renames());

        var named = new Dictionary<int, string> { [7] = "Aaa Renamed", [30] = "Newer Still", [1024] = "The Mask" };
        for (int slot = 0; slot < CardTexts.Records; slot++)
            Assert.Equal(named.GetValueOrDefault(slot, NameLikeClient(Names(), slot)), NameLikeClient(built.Names!, slot));
        // Nothing of the longer old name is left.
        Assert.Equal("Aaa Renamed".Length, built.Names.AsSpan(7 * 64, 64).LastIndexOfAnyExcept((byte)0) + 1);

        // Both files' ranks, then the others in the order the first left them.
        int[] order = [7, 30, .. new[] { 40, 1024 }.Concat(Ranked().Except(Nameless)).Where(slot => slot != 7)];
        Assert.Equal(order, SlotsByRank(built.Order!));

        var (texts, index) = Texts();
        var added = new Dictionary<int, string>
        {
            [30] = "Its text.<BR>- More of it.",
            [50] = "Names \"Aaa Renamed\".",
            [60] = "A new text.",
            [1024] = "The mask's text.",
        };
        for (int slot = 0; slot < CardTexts.Records; slot++)
            Assert.Equal(added.GetValueOrDefault(slot, TextLikeClient(texts, index, slot)), TextLikeClient(built.Texts!, built.Index!, slot));
    }

    [Fact]
    public void NewNamesGoOverAShorterOne()
    {
        var renames = CardTexts.Parse(Bytes("cardnames\t1\nENG\t7\t5\tX\t\n"), CardTexts.RenamesHead)!;
        var built = CardTexts.Build("ENG", [], Tables(), renames);
        Assert.Equal("X", NameLikeClient(built.Names!, 7));
        Assert.All(built.Names!.AsSpan(7 * 64 + 1, 63).ToArray(), b => Assert.Equal(0, b));
        Assert.Equal(7, SlotsByRank(built.Order!)[5]);
        Assert.Null(built.Texts);
        // Only the file's language changes.
        Assert.Same(CardTexts.Tables.None, CardTexts.Build("GER", [], Tables(), renames));
    }

    [Fact]
    public void NewNamesGoWithTheRestOfALanguageOrNotAtAll()
    {
        var own = Tables();
        own[CardTexts.Entry("Name", "ENG")] = Named();
        Assert.Same(CardTexts.Tables.None, CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, own, Renames()));
        own = Tables();
        own.Remove(CardTexts.Entry("Sort", "ENG"));
        Assert.Same(CardTexts.Tables.None, CardTexts.Build("ENG", [], own, Renames()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("cardnames\t9\n")]
    [InlineData("cardnames\t1\nENG\t7\t\tName\t\n")]
    public void WithoutNewNamesNothingChanges(string? text)
    {
        Install();
        PutFile();
        if (text is not null)
            PutNewer(text);
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        var english = CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, Tables());
        Assert.Equal(english.Names, File.ReadAllBytes(At("Name", "ENG")));
        Assert.Equal(english.Order, File.ReadAllBytes(At("Sort", "ENG")));
        Assert.Equal(english.Texts, File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(english.Index, File.ReadAllBytes(At("Indx", "ENG")));
    }

    [Fact]
    public void WritesNewNamesOverTheFile()
    {
        Install();
        PutFile();
        PutNewer();
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        var english = CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, Tables(), Renames());
        Assert.Equal(english.Names, File.ReadAllBytes(At("Name", "ENG")));
        Assert.Equal(english.Order, File.ReadAllBytes(At("Sort", "ENG")));
        Assert.Equal(english.Texts, File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(english.Index, File.ReadAllBytes(At("Indx", "ENG")));
        // Spanish has no new names.
        Assert.Equal("M\u00e1scara", NameLikeClient(File.ReadAllBytes(At("Name", "SPA")), 30));
    }

    [Theory]
    [InlineData("Name", "short")]
    [InlineData("Name", "long")]
    [InlineData("Name", "gone")]
    [InlineData("Name", "named")]
    [InlineData("Name", "last byte")]
    [InlineData("Name", "ypk1")]
    [InlineData("Desc", "ypk1")]
    [InlineData("Indx", "ypk1")]
    [InlineData("Sort", "short")]
    [InlineData("Sort", "long")]
    [InlineData("Sort", "gone")]
    [InlineData("Sort", "twice")]
    [InlineData("Sort", "beyond")]
    [InlineData("Desc", "open end")]
    [InlineData("Desc", "empty")]
    [InlineData("Desc", "gone")]
    [InlineData("Indx", "short")]
    [InlineData("Indx", "gone")]
    [InlineData("Indx", "past end")]
    public void LeavesOtherTablesAlone(string table, string how)
    {
        var own = Tables();
        string entry = CardTexts.Entry(table, "ENG");
        var bytes = (byte[])own[entry].Clone();
        own[entry] = how switch
        {
            "short" => bytes[..^2],
            "long" => [.. bytes, 0, 0],
            "named" => Named(),
            "open end" => bytes[..^1],
            "empty" => [],
            _ => bytes,
        };
        switch (how)
        {
            case "gone":
                own.Remove(entry);
                break;
            case "last byte":
                bytes[CardTexts.Slot * CardTexts.RecordLength + 63] = 1;
                break;
            case "ypk1":
                "YPK1"u8.CopyTo(bytes);
                break;
            case "twice":
                bytes.AsSpan(2, 2).CopyTo(bytes.AsSpan(4));
                break;
            case "beyond":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 2350);
                break;
            case "past end":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(30 * 4), (uint)Texts().Texts.Length);
                break;
        }
        var rows = CardTexts.Parse(Bytes(Good))!;
        Assert.Same(CardTexts.Tables.None, CardTexts.Build("ENG", rows, own));
        Assert.NotNull(CardTexts.Build("SPA", rows, own).Names);
    }

    [Theory]
    [InlineData("other number")]
    [InlineData("short numbers")]
    [InlineData("long numbers")]
    [InlineData("no numbers")]
    public void LeavesOtherClientsAlone(string how)
    {
        var own = Tables();
        own[CardTexts.NumberEntry] = how switch
        {
            "other number" => Numbers(1257),
            "short numbers" => Numbers()[..4700],
            _ => [.. Numbers(), 0, 0],
        };
        if (how == "no numbers")
            own.Remove(CardTexts.NumberEntry);
        Assert.All(CardTexts.Languages, language => Assert.Same(CardTexts.Tables.None, CardTexts.Build(language, CardTexts.Names, own)));
    }

    [Fact]
    public void WritesTablesToBc()
    {
        Install();
        PutFile();
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        Assert.Equal(
            Sorted(CardTexts.Entry("Name", "ENG"), CardTexts.Entry("Sort", "ENG"), CardTexts.Entry("Desc", "ENG"), CardTexts.Entry("Indx", "ENG"),
                CardTexts.Entry("Name", "SPA"), CardTexts.Entry("Sort", "SPA")),
            Written());
        var rows = CardTexts.Parse(Bytes(Good))!;
        var english = CardTexts.Build("ENG", rows, Tables());
        Assert.Equal(english.Names, File.ReadAllBytes(At("Name", "ENG")));
        Assert.Equal(english.Order, File.ReadAllBytes(At("Sort", "ENG")));
        Assert.Equal(english.Texts, File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(english.Index, File.ReadAllBytes(At("Indx", "ENG")));
        Assert.Equal(CardTexts.Build("SPA", rows, Tables()).Names, File.ReadAllBytes(At("Name", "SPA")));

        // The same again writes nothing.
        var old = new DateTime(2006, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        foreach (string entry in Written())
            File.SetLastWriteTimeUtc(Path.Combine(Bc, entry), old);
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        Assert.All(Written(), entry => Assert.Equal(old, File.GetLastWriteTimeUtc(Path.Combine(Bc, entry))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("cardtexts\t9\n")]
    public void NamesCardWithoutFile(string? text)
    {
        Install();
        if (text is not null)
            PutFile(text);
        // From an earlier file.
        foreach (string entry in CardTexts.Entries)
            Put(Path.Combine(Bc, entry), [1, 2, 3]);
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        Assert.Equal(NameTables, Written());
        foreach (var row in CardTexts.Names)
        {
            var table = File.ReadAllBytes(At("Name", row.Language));
            var own = Names();
            Assert.Equal(row.Name, NameLikeClient(table, 1024));
            var changed = Enumerable.Range(0, table.Length).Where(i => table[i] != own[i]);
            Assert.Equal(Enumerable.Range(0x10000, row.Name.Length), changed);
        }
    }

    [Fact]
    public void GuardsEachLanguage()
    {
        var tables = Tables();
        // GER names the record already, and FRA is not in the archive.
        tables[CardTexts.Entry("Name", "GER")] = Named();
        tables.Remove(CardTexts.Entry("Name", "FRA"));
        Install(tables);
        Put(At("Name", "GER"), [1, 2, 3]);
        Put(At("Name", "FRA"), [4, 5, 6]);
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        Assert.Equal(NameTables.Except([CardTexts.Entry("Name", "GER"), CardTexts.Entry("Name", "FRA")]), Written());
    }

    [Fact]
    public void UnscramblesTables()
    {
        Install(Tables().ToDictionary(table => table.Key, table => GameArchiveTests.Scrambled(table.Value)));
        PutFile();
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        var built = CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, Tables());
        Assert.Equal(built.Names, File.ReadAllBytes(At("Name", "ENG")));
        Assert.Equal(built.Texts, File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(built.Index, File.ReadAllBytes(At("Indx", "ENG")));
    }

    [Fact]
    public void ReadsTheClientsTables()
    {
        Install(patch: "newer.dat\r\nmerge.dat\r\n");
        Archive(Path.Combine(Game, "newer.dat"),
            CardTexts.Languages.ToDictionary(language => CardTexts.Entry("Name", language), _ => Named()));
        Assert.Equal(CardTextsOutcome.None, CardTexts.Write(Bc, Game));
        Assert.False(Directory.Exists(Bc));
    }

    [Fact]
    public void OddPatchListWritesNothing()
    {
        Install(patch: "..\\elsewhere.dat\r\nmerge.dat\r\n");
        PutFile();
        foreach (string entry in CardTexts.Entries)
            Put(Path.Combine(Bc, entry), [1, 2, 3]);
        Assert.Equal(CardTextsOutcome.None, CardTexts.Write(Bc, Game));
        Assert.Empty(Written());
    }

    [Fact]
    public void NoGameRemovesFiles()
    {
        Put(At("Name", "ENG"), [1, 2, 3]);
        Directory.CreateDirectory(Game);
        Assert.Equal(CardTextsOutcome.None, CardTexts.Write(Bc, Game));
        Assert.Empty(Written());
        Directory.Delete(Bc, recursive: true);
        Assert.Equal(CardTextsOutcome.None, CardTexts.Write(Bc, Game));
        Assert.False(Directory.Exists(Bc));
    }

    [Theory]
    [InlineData("")]
    [InlineData("data")]
    [InlineData(@"data\bin")]
    public void RefusesLinkedFolder(string under)
    {
        Install();
        Directory.CreateDirectory(Outside);
        string link = Path.Combine(Bc, under);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CardPicturesTests.Link("/J", link, Outside);
        try
        {
            Assert.Equal(CardTextsOutcome.Unwritable, CardTexts.Write(Bc, Game));
            Assert.Empty(Directory.GetFileSystemEntries(Outside));
        }
        finally
        {
            // The link only, not what it points to.
            Directory.Delete(link);
        }
    }

    [Fact]
    public void LockedNamesStay()
    {
        Install();
        Put(At("Name", "ENG"), [1, 2, 3]);
        using (new FileStream(At("Name", "ENG"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(CardTextsOutcome.Unwritable, CardTexts.Write(Bc, Game));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(At("Name", "ENG")));
        Assert.Equal(NameTables, Written());
        Assert.All(CardTexts.Names.Where(row => row.Language != "ENG"),
            row => Assert.Equal(row.Name, NameLikeClient(File.ReadAllBytes(At("Name", row.Language)), 1024)));
    }

    // An index never stands beside texts it wasn't made for.
    [Theory]
    [InlineData("Desc")]
    [InlineData("Indx")]
    public void LockedTextsKeepNoOtherIndex(string locked)
    {
        Install();
        PutFile();
        Put(At("Desc", "ENG"), [4, 5, 6]);
        Put(At("Indx", "ENG"), [7, 8, 9]);
        using (new FileStream(At(locked, "ENG"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(CardTextsOutcome.Unwritable, CardTexts.Write(Bc, Game));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(locked == "Indx", File.Exists(At("Indx", "ENG")));
        Assert.True(File.Exists(At("Name", "SPA")));
        Assert.DoesNotContain(Written(), entry => entry.EndsWith(".new", StringComparison.Ordinal));
        // The next Play puts it right.
        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        var built = CardTexts.Build("ENG", CardTexts.Parse(Bytes(Good))!, Tables());
        Assert.Equal(built.Texts, File.ReadAllBytes(At("Desc", "ENG")));
        Assert.Equal(built.Index, File.ReadAllBytes(At("Indx", "ENG")));
    }

    [Fact]
    public void FailedWriteLeavesNoOldTexts()
    {
        Install();
        PutFile();
        Put(At("Desc", "ENG"), [4, 5, 6]);
        Put(At("Indx", "ENG"), [7, 8, 9]);
        Directory.CreateDirectory(At("Desc", "ENG") + ".new");
        Assert.Equal(CardTextsOutcome.Unwritable, CardTexts.Write(Bc, Game));
        Assert.False(File.Exists(At("Desc", "ENG")));
        Assert.False(File.Exists(At("Indx", "ENG")));
        Assert.True(File.Exists(At("Name", "SPA")));
    }

    [InstalledGameFact]
    public void InstalledGameGetsNames()
    {
        var own = GameArchive.Read(GameArchive.InFolder(InstalledGame.Folder!), [CardTexts.NumberEntry, .. CardTexts.Entries]);
        Assert.Equal(21, own.Count);
        foreach (var pin in Pins)
        {
            var input = own[CardTexts.Entry("Name", pin.Code)];
            var row = CardTexts.Names.Single(row => row.Language == pin.Code);
            var built = CardTexts.Build(pin.Code, CardTexts.Names, own);
            Assert.NotNull(built.Names);
            output.WriteLine($"{pin.Code}: {Hash(input)} -> {Hash(built.Names)}");
            Assert.Equal(pin.InputSha, Hash(input));
            Assert.Equal(pin.OutputSha, Hash(built.Names));
            Assert.Equal(row.Name, NameLikeClient(built.Names, 1024));
        }
    }

    // Every empty entry of a real install takes a name, a place and a text.
    [InstalledGameFact]
    public void InstalledGameGetsTexts()
    {
        var own = GameArchive.Read(GameArchive.InFolder(InstalledGame.Folder!), [CardTexts.NumberEntry, .. CardTexts.Entries]);
        foreach (string language in CardTexts.Languages)
        {
            var (names, order) = (own[CardTexts.Entry("Name", language)], own[CardTexts.Entry("Sort", language)]);
            var (texts, index) = (own[CardTexts.Entry("Desc", language)], own[CardTexts.Entry("Indx", language)]);
            var slots = Enumerable.Range(1, CardTexts.Records - 1).ToList();
            var nameless = slots.Where(slot => NameLikeClient(names, slot).Length == 0).ToList();
            var textless = slots.Where(slot => TextLikeClient(texts, index, slot).Length == 0).ToList();
            var rows = nameless.Union(textless).Select(slot => new CardTexts.Row(language, slot,
                nameless.Contains(slot) ? nameless.IndexOf(slot) * 10 : null, nameless.Contains(slot) ? $"New {slot}" : "",
                textless.Contains(slot) ? $"Text of {slot}." : "")).ToList();
            var built = CardTexts.Build(language, rows, own);
            output.WriteLine($"{language}: {nameless.Count} names, {textless.Count} texts");
            Assert.NotNull(built.Names);
            var ranked = SlotsByRank(built.Order!);
            Assert.Equal(nameless, nameless.Select((_, i) => ranked[i * 10]));
            Assert.Equal(SlotsByRank(order).Except(nameless), ranked.Except(nameless));
            foreach (int slot in slots)
            {
                string name = NameLikeClient(names, slot), text = TextLikeClient(texts, index, slot);
                Assert.Equal(name.Length > 0 ? name : $"New {slot}", NameLikeClient(built.Names, slot));
                Assert.Equal(text.Length > 0 ? text : $"Text of {slot}.", TextLikeClient(built.Texts!, built.Index!, slot));
            }
        }
    }
}
