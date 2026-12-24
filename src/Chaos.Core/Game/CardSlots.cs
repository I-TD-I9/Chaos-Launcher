using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Chaos.Game;

/// <summary>Card slots past the client's own, each one more picture of a card it has.</summary>
public static class CardSlots
{
    // Comes with the card pictures.
    internal const string FileName = @"data\card\list_card.txt";

    // The last slot the patched client counts with.
    internal const int Last = 2560;
    internal const int Records = Last + 1;

    // An added slot has its card's number, and from here on one of its own for the deck files.
    internal const int OwnNumbers = 0xC00;

    const ushort NoCard = 0xFFFF;

    internal const string LimitEntry = @"data\bin\CARD_Max.bin";
    internal const string ReleaseEntry = @"data\bin\CARD_Release.bin";
    internal const string PropertyEntry = @"data\bin\CARD_Prop.bin";
    internal const string ListEntry = @"data\bin\CARD_ListSort.bin";
    internal const string SlotEntry = @"data\bin\CARD_IntID.bin";

    // The client may run in any of them.
    internal static readonly IReadOnlyList<string> Languages = [.. CardTexts.Languages, "JPN", "KOR"];

    static readonly string[] Common = [CardTexts.NumberEntry, LimitEntry, ReleaseEntry, PropertyEntry, ListEntry, SlotEntry];

    // Read from bc ahead of merge.dat.
    public static IEnumerable<string> Entries =>
        Common.Concat(Languages.SelectMany(language => new[] { "Name", "Sort", "Indx" }.Select(table => CardTexts.Entry(table, language))));

    /// <summary>The tables for the added slots, those of a language with the texts it already had.</summary>
    internal sealed record Set(IReadOnlyDictionary<string, byte[]> Common, IReadOnlyDictionary<string, CardTexts.Tables> Languages);

    // The card of each added slot, none for a list with anything odd in it.
    internal static IReadOnlyList<int> Parse(byte[] list)
    {
        var lines = Encoding.Latin1.GetString(list).Split("\r\n").Where(line => line.Length > 0 && !line.StartsWith("//")).ToList();
        if (lines.Count > Records)
            return [];
        var cards = new List<int>();
        foreach (string line in lines.Skip(CardTexts.Records))
        {
            if (line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries) is not [_, var card]
                || !int.TryParse(card, NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
                || slot is < 1 or >= CardTexts.Records)
                return [];
            cards.Add(slot);
        }
        return cards;
    }

    // All of the tables or none.
    internal static Set? Build(IReadOnlyList<int> cards, IReadOnlyDictionary<string, byte[]> own,
                               IReadOnlyDictionary<string, CardTexts.Tables> built)
    {
        if (cards.Count == 0 || !CardTexts.Supported(own)
            || Own(own, CardTexts.NumberEntry, CardTexts.Records * 2) is not { } numbers
            || Own(own, LimitEntry, CardTexts.Records * 2) is not { } limits
            || Own(own, ReleaseEntry, CardTexts.Records * 2) is not { } released
            || Own(own, PropertyEntry, CardTexts.Records * 4) is not { } properties
            || Own(own, ListEntry, CardTexts.Slots * 2) is not { } listed
            || Own(own, SlotEntry, CardTexts.Slots * 2) is not { } slots
            || Own(own, CardTexts.Entry("Name", "JPN"), CardTexts.Records * CardTexts.RecordLength) is not { } known
            || Rank(listed, known, cards) is not { } list)
            return null;

        var languages = new Dictionary<string, CardTexts.Tables>();
        foreach (string language in Languages)
        {
            var had = built.GetValueOrDefault(language, CardTexts.Tables.None);
            if ((had.Names ?? own.GetValueOrDefault(CardTexts.Entry("Name", language))) is not { Length: CardTexts.Records * CardTexts.RecordLength } names
                || (had.Order ?? own.GetValueOrDefault(CardTexts.Entry("Sort", language))) is not { Length: CardTexts.Slots * 2 } order
                || (had.Index ?? own.GetValueOrDefault(CardTexts.Entry("Indx", language))) is not { Length: CardTexts.Slots * 4 } index
                || Rank(order, known, cards) is not { } ranked)
                return null;
            languages[language] = new(Copy(names, CardTexts.RecordLength, cards), ranked, had.Texts, InPlace(index, 4, cards));
        }

        var more = Copy(numbers, 2, cards);
        for (int slot = CardTexts.Records + cards.Count; slot < Records; slot++)
            BinaryPrimitives.WriteUInt16LittleEndian(more.AsSpan(slot * 2), NoCard);
        var shown = new byte[Records * 2];
        released.CopyTo(shown, 0);
        // The patched client reads the last slot in use here.
        BinaryPrimitives.WriteUInt16LittleEndian(shown, (ushort)(CardTexts.Records - 1 + cards.Count));
        var back = (byte[])slots.Clone();
        for (int i = 0; i < cards.Count; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(back.AsSpan((OwnNumbers + i) * 2), (ushort)(CardTexts.Records + i));
        return new(new Dictionary<string, byte[]>
        {
            [CardTexts.NumberEntry] = more,
            [LimitEntry] = Copy(limits, 2, cards),
            [ReleaseEntry] = shown,
            [PropertyEntry] = Copy(properties, 4, cards),
            [ListEntry] = list,
            [SlotEntry] = back,
        }, languages);
    }

    internal static void Place(string folder, Set? set)
    {
        foreach (string entry in Common)
            CardTexts.Put(Path.Combine(folder, entry), set?.Common[entry]);
    }

    static byte[]? Own(IReadOnlyDictionary<string, byte[]> own, string entry, int length) =>
        own.GetValueOrDefault(entry) is { } table && table.Length == length ? table : null;

    static byte[] Copy(byte[] table, int length, IReadOnlyList<int> cards)
    {
        var longer = new byte[Records * length];
        table.CopyTo(longer, 0);
        return InPlace(longer, length, cards);
    }

    static byte[] InPlace(byte[] table, int length, IReadOnlyList<int> cards)
    {
        var filled = (byte[])table.Clone();
        for (int i = 0; i < cards.Count; i++)
            table.AsSpan(cards[i] * length, length).CopyTo(filled.AsSpan((CardTexts.Records + i) * length));
        return filled;
    }

    // Behind the card and the pictures it already has.
    static byte[]? Rank(byte[] order, byte[] names, IReadOnlyList<int> cards)
    {
        var slots = new int[CardTexts.Records - 1];
        for (int slot = 1; slot < CardTexts.Records; slot++)
        {
            int rank = BinaryPrimitives.ReadUInt16LittleEndian(order.AsSpan(slot * 2));
            if (rank >= slots.Length || slots[rank] != 0)
                return null;
            slots[rank] = slot;
        }
        var ranked = slots.ToList();
        for (int i = 0; i < cards.Count; i++)
        {
            var name = Name(names, cards[i]);
            int at = ranked.IndexOf(cards[i]) + 1;
            while (at < ranked.Count && (ranked[at] >= CardTexts.Records ? cards[ranked[at] - CardTexts.Records] == cards[i] : Name(names, ranked[at]).SequenceEqual(name)))
                at++;
            ranked.Insert(at, CardTexts.Records + i);
        }
        var filled = (byte[])order.Clone();
        for (int rank = 0; rank < ranked.Count; rank++)
            BinaryPrimitives.WriteUInt16LittleEndian(filled.AsSpan(ranked[rank] * 2), (ushort)rank);
        return filled;
    }

    static ReadOnlySpan<byte> Name(byte[] names, int slot) => names.AsSpan(slot * CardTexts.RecordLength, CardTexts.RecordLength);
}
