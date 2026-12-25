using System.Buffers.Binary;
using System.Text;
using Chaos.Client;
using Chaos.Game;

namespace Chaos.Tests;

public sealed class CardSlotsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-slots-" + Guid.NewGuid().ToString("N"));

    string Bc => Path.Combine(root, "bc");
    string Game => Path.Combine(root, "game");

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    static ushort Word(byte[] table, int slot) => BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(slot * 2));

    static uint Long(byte[] table, int slot) => BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(slot * 4));

    static byte[] Words(int count, Func<int, int> value)
    {
        var table = new byte[count * 2];
        for (int slot = 0; slot < CardTexts.Records; slot++)
            BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(slot * 2), (ushort)value(slot));
        return table;
    }

    static byte[] Longs(int count, Func<int, uint> value)
    {
        var table = new byte[count * 4];
        for (int slot = 0; slot < CardTexts.Records; slot++)
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(slot * 4), value(slot));
        return table;
    }

    // 11 is a second picture of 10.
    static string NameOf(int slot) => slot is 10 or 11 ? "Twice" : $"Card {slot}";

    static byte[] Names()
    {
        var table = new byte[CardTexts.Records * CardTexts.RecordLength];
        for (int slot = 1; slot < CardTexts.Records; slot++)
            Encoding.ASCII.GetBytes(NameOf(slot), table.AsSpan(slot * CardTexts.RecordLength));
        return table;
    }

    static Dictionary<string, byte[]> Tables()
    {
        var tables = new Dictionary<string, byte[]>
        {
            [CardTexts.NumberEntry] = Words(CardTexts.Records, slot => slot == CardTexts.Slot ? CardTexts.Number : slot == 0 ? 0xFFFF : slot + 5000),
            [CardSlots.LimitEntry] = Words(CardTexts.Records, slot => slot % 4),
            [CardSlots.ReleaseEntry] = Words(CardTexts.Records, slot => slot == 0 ? 0 : 1),
            [CardSlots.PropertyEntry] = Longs(CardTexts.Records, slot => (uint)slot * 7919),
            [CardSlots.ListEntry] = Words(CardTexts.Slots, slot => Math.Max(0, slot - 1)),
            [CardSlots.SlotEntry] = Words(CardTexts.Slots, slot => slot + 1 < CardTexts.Records ? slot + 1 : 0),
        };
        foreach (string language in CardSlots.Languages)
        {
            tables[CardTexts.Entry("Name", language)] = Names();
            tables[CardTexts.Entry("Sort", language)] = Words(CardTexts.Slots, slot => slot == 0 ? 0 : CardTexts.Records - 1 - slot);
            tables[CardTexts.Entry("Desc", language)] = Bytes("\0a text\0");
            tables[CardTexts.Entry("Indx", language)] = Longs(CardTexts.Slots, slot => (uint)(slot % 2));
        }
        return tables;
    }

    static readonly IReadOnlyDictionary<string, CardTexts.Tables> Nothing = new Dictionary<string, CardTexts.Tables>();

    static byte[] List(params string[] added) =>
        Bytes("// pictures\r\n\r\n" + string.Concat(Enumerable.Range(0, CardTexts.Records).Select(slot => $"{slot}.bmp\r\n").Concat(added.Select(line => line + "\r\n"))));

    static string NameLikeClient(byte[] table, int slot)
    {
        var record = table.AsSpan(slot * 64, 64);
        return Encoding.Latin1.GetString(record[..record.IndexOf((byte)0)]);
    }

    [Fact]
    public void ReadsAddedSlots()
    {
        Assert.Empty(CardSlots.Parse(List()));
        Assert.Equal([10, 806, 10], CardSlots.Parse(List("bc2351.jpg 10", "bc2352.jpg\t806", "bc2353.jpg  10 ")));
    }

    [Theory]
    [InlineData("bc2351.jpg")]
    [InlineData("bc2351.jpg 0")]
    [InlineData("bc2351.jpg 2351")]
    [InlineData("bc2351.jpg -1")]
    [InlineData("bc2351.jpg x")]
    [InlineData("bc2351.jpg 10 11")]
    public void OddLineAddsNothing(string line) => Assert.Empty(CardSlots.Parse(List("bc2351.jpg 10", line)));

    [Fact]
    public void AddsNoMoreThanTheClientHolds()
    {
        string[] lines = [.. Enumerable.Repeat("a.jpg 10", CardSlots.Last - CardTexts.Records + 1)];
        Assert.Equal(CardSlots.Last - 2350, CardSlots.Parse(List(lines)).Count);
        Assert.Empty(CardSlots.Parse(List([.. lines, "a.jpg 10"])));
    }

    [Fact]
    public void AddedSlotsAreTheirCards()
    {
        var own = Tables();
        var set = CardSlots.Build([10, 806, 10], own, Nothing)!;
        var numbers = set.Common[CardTexts.NumberEntry];
        Assert.Equal(CardSlots.Records * 2, numbers.Length);
        Assert.Equal(own[CardTexts.NumberEntry], numbers[..(CardTexts.Records * 2)]);
        Assert.Equal([5010, 5806, 5010, 0xFFFF, 0xFFFF], new[] { 2351, 2352, 2353, 2354, CardSlots.Last }.Select(slot => (int)Word(numbers, slot)));
        Assert.Equal([2, 2, 2, 0], new[] { 2351, 2352, 2353, 2354 }.Select(slot => (int)Word(set.Common[CardSlots.LimitEntry], slot)));
        var properties = set.Common[CardSlots.PropertyEntry];
        Assert.Equal(CardSlots.Records * 4, properties.Length);
        Assert.Equal([79190u, 806 * 7919u, 79190u, 0u], new[] { 2351, 2352, 2353, 2354 }.Select(slot => Long(properties, slot)));
        // Out of the lists a duel asks from, with the last slot in record 0.
        var released = set.Common[CardSlots.ReleaseEntry];
        Assert.Equal([2353, 1, 1, 0, 0, 0], new[] { 0, 1, 2350, 2351, 2353, CardSlots.Last }.Select(slot => (int)Word(released, slot)));
    }

    [Fact]
    public void DeckFileNumbersLeadBack()
    {
        var own = Tables();
        var slots = CardSlots.Build([10, 806, 10], own, Nothing)!.Common[CardSlots.SlotEntry];
        Assert.Equal([0, 2351, 2352, 2353, 0], new[] { 0xBFF, 0xC00, 0xC01, 0xC02, 0xC03 }.Select(number => (int)Word(slots, number)));
        Assert.Equal(own[CardSlots.SlotEntry][..(0xC00 * 2)], slots[..(0xC00 * 2)]);
        // The routine adds the same, up to the last slot, below the client's own bound.
        Assert.Equal(CardSlots.OwnNumbers - CardTexts.Records, BinaryPrimitives.ReadInt32LittleEndian(ClientPatcher.SlotsStub[^10..^6]));
        Assert.Equal(CardSlots.Last, BinaryPrimitives.ReadInt32LittleEndian(ClientPatcher.SlotsStub[^17..^13]));
        Assert.True(CardSlots.OwnNumbers + CardSlots.Last - CardTexts.Records < 0xFA0);
    }

    [Fact]
    public void AddedSlotsFollowTheirCards()
    {
        var set = CardSlots.Build([10, 806, 10], Tables(), Nothing)!;
        var list = set.Common[CardSlots.ListEntry];
        Assert.Equal(CardTexts.Slots * 2, list.Length);
        int[] slots = [.. Enumerable.Range(1, 2353).OrderBy(slot => Word(list, slot))];
        // Behind the picture that was there.
        Assert.Equal([10, 11, 2351, 2353, 12], slots[9..14]);
        Assert.Equal([806, 2352, 807], slots[(806 - 1 + 2)..(806 - 1 + 5)]);
        Assert.Equal(Enumerable.Range(0, 2353), slots.Select(slot => (int)Word(list, slot)));
        // By name, where 11 comes ahead of 10.
        var order = set.Languages["KOR"].Order!;
        Assert.Equal([12, 11, 10, 2351, 2353, 9], Enumerable.Range(1, 2353).OrderBy(slot => Word(order, slot)).SkipWhile(slot => slot != 12).Take(6));
    }

    [Fact]
    public void EveryLanguageHasTheirNamesAndTexts()
    {
        var own = Tables();
        var set = CardSlots.Build([806], own, Nothing)!;
        Assert.Equal(CardSlots.Languages, set.Languages.Keys);
        foreach (var tables in set.Languages.Values)
        {
            Assert.Equal(CardSlots.Records * 64, tables.Names!.Length);
            Assert.Equal(["Card 806", "Card 806", "", ""], new[] { 806, 2351, 2352, CardSlots.Last }.Select(slot => NameLikeClient(tables.Names, slot)));
            Assert.Equal(Long(tables.Index!, 806), Long(tables.Index!, 2351));
            Assert.Null(tables.Texts);
        }
    }

    [Fact]
    public void AddedSlotsTakeTheNewTexts()
    {
        var own = Tables();
        var names = Names();
        Encoding.ASCII.GetBytes("New name", names.AsSpan(806 * 64));
        var texts = Bytes("\0a text\0more\0");
        var index = (byte[])own[CardTexts.Entry("Indx", "ENG")].Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(806 * 4), 8);
        var built = new Dictionary<string, CardTexts.Tables> { ["ENG"] = new(names, null, texts, index) };
        var set = CardSlots.Build([806], own, built)!;
        Assert.Equal("New name", NameLikeClient(set.Languages["ENG"].Names!, 2351));
        Assert.Equal(8u, Long(set.Languages["ENG"].Index!, 2351));
        Assert.Same(texts, set.Languages["ENG"].Texts);
        Assert.Equal("Card 806", NameLikeClient(set.Languages["GER"].Names!, 2351));
    }

    [Fact]
    public void OtherTablesAddNothing()
    {
        Assert.Null(CardSlots.Build([], Tables(), Nothing));
        foreach (string entry in Tables().Keys.Where(entry => !entry.Contains("Desc")))
        {
            var own = Tables();
            own[entry] = own[entry][..^2];
            Assert.Null(CardSlots.Build([10], own, Nothing));
            own.Remove(entry);
            Assert.Null(CardSlots.Build([10], own, Nothing));
        }
        var twice = Tables();
        BinaryPrimitives.WriteUInt16LittleEndian(twice[CardSlots.ListEntry].AsSpan(10 * 2), 10);
        Assert.Null(CardSlots.Build([10], twice, Nothing));
    }

    [Fact]
    public void WritesAndRemovesTables()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game, "patch.txt"), "merge.dat\r\n");
        GameArchiveTests.Write(Path.Combine(Game, "merge.dat"), [.. Tables().Select(table => GameArchiveTests.Stored.Raw(table.Key, table.Value))]);
        string list = Path.Combine(Bc, CardSlots.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);

        File.WriteAllBytes(list, List("bc2351.jpg 806"));
        CardTexts.Write(Bc, Game);
        Assert.All(CardSlots.Entries, entry => Assert.True(File.Exists(Path.Combine(Bc, entry)), entry));
        Assert.Equal(5806, Word(File.ReadAllBytes(Path.Combine(Bc, CardTexts.NumberEntry)), 2351));
        Assert.Equal("Card 806", NameLikeClient(File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Name", "JPN"))), 2351));
        Assert.False(File.Exists(Path.Combine(Bc, CardTexts.Entry("Desc", "JPN"))));

        File.WriteAllBytes(list, List());
        CardTexts.Write(Bc, Game);
        Assert.All(CardSlots.Entries, entry => Assert.False(File.Exists(Path.Combine(Bc, entry)), entry));
    }

    [Fact]
    public void AddedSlotsHaveTheirCardsNewNames()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game, "patch.txt"), "merge.dat\r\n");
        GameArchiveTests.Write(Path.Combine(Game, "merge.dat"), [.. Tables().Select(table => GameArchiveTests.Stored.Raw(table.Key, table.Value))]);
        string list = Path.Combine(Bc, CardSlots.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllBytes(list, List("bc2351.jpg 806", "bc2352.jpg 10"));
        // These tables name every slot, the one with the built-in name too.
        File.WriteAllBytes(Path.Combine(Bc, CardTexts.FileName), Bytes("cardtexts\t1\n"));
        File.WriteAllBytes(Path.Combine(Bc, CardTexts.RenamesFileName), Bytes("cardnames\t1\nENG\t806\t0\tNew name\tNew text.\n"));

        Assert.Equal(CardTextsOutcome.Written, CardTexts.Write(Bc, Game));
        var names = File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Name", "ENG")));
        Assert.Equal(["New name", "New name", "Twice"], new[] { 806, 2351, 2352 }.Select(slot => NameLikeClient(names, slot)));
        // Behind its card, which is first now.
        var order = File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Sort", "ENG")));
        Assert.Equal((0, 1), (Word(order, 806), Word(order, 2351)));
        var texts = File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Desc", "ENG")));
        var index = File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Indx", "ENG")));
        Assert.Equal(Long(index, 806), Long(index, 2351));
        Assert.Equal("New text.\0", Encoding.Latin1.GetString(texts.AsSpan((int)Long(index, 2351))));
        Assert.Equal("Card 806", NameLikeClient(File.ReadAllBytes(Path.Combine(Bc, CardTexts.Entry("Name", "GER"))), 2351));
    }
}
