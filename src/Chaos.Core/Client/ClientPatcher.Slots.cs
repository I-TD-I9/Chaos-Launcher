namespace Chaos.Client;

public static partial class ClientPatcher
{
    internal const uint SlotsVa = 0xB9A000;

    internal static ReadOnlySpan<byte> SlotsStub =>
    [
        // The last slot in use, kept in the release table.
        0x52, 0x6A, 0x00, 0xE8, 0xA8, 0x83, 0x86, 0xFF, 0x83, 0xC4, 0x04, 0x5A, 0x25, 0xFF, 0xFF, 0x00,
        0x00, 0x75, 0x05, 0xB8, 0x2E, 0x09, 0x00, 0x00, 0xC3,
        // The end of the card list.
        0x51, 0x8B, 0x8E, 0x90, 0x51, 0x00, 0x00, 0xC1, 0xE1, 0x02, 0x39, 0xC8, 0x59, 0xC3,
        // The deck's copies of the card in its other slots.
        0x53, 0x56, 0x57, 0x0F, 0xB7, 0x5C, 0x24, 0x10, 0x8B, 0x74, 0x24, 0x14, 0xBF, 0x01, 0x00, 0x00,
        0x00, 0x66, 0xF7, 0x04, 0x7D, 0x60, 0x05, 0xB8, 0x00, 0x00, 0x3F, 0x74, 0x2B, 0xE8, 0x33, 0x00,
        0x00, 0x00, 0x74, 0x24, 0x0F, 0xB7, 0x04, 0x7D, 0x60, 0x05, 0xB8, 0x00, 0x89, 0xC1, 0xC1, 0xE9,
        0x08, 0x83, 0xE1, 0x03, 0x01, 0x0E, 0x89, 0xC1, 0xC1, 0xE9, 0x0A, 0x83, 0xE1, 0x03, 0x01, 0x0E,
        0xC1, 0xE8, 0x0C, 0x83, 0xE0, 0x03, 0x01, 0x06, 0x47, 0x81, 0xFF, 0x00, 0x0A, 0x00, 0x00, 0x76,
        0xC0, 0x5F, 0x5E, 0x5B, 0xC3,
        // Whether two slots are one card.
        0x31, 0xC0, 0x39, 0xDF, 0x74, 0x0C, 0x53, 0x57, 0xE8, 0x87, 0x3E, 0xA0, 0xFF, 0x83, 0xC4, 0x08,
        0x85, 0xC0, 0xC3,
        // The same over the lists of the deck editor.
        0x53, 0x55, 0x56, 0x57, 0x89, 0xCD, 0x0F, 0xB7, 0x5C, 0x24, 0x14, 0x31, 0xD2, 0x8B, 0x74, 0x15,
        0x48, 0x3B, 0x74, 0x15, 0x4C, 0x73, 0x1A, 0x8B, 0x7E, 0x04, 0x8B, 0x7F, 0x5C, 0x52, 0xE8, 0xCA,
        0xFF, 0xFF, 0xFF, 0x5A, 0x74, 0x06, 0x8B, 0x44, 0x24, 0x18, 0xFF, 0x00, 0x83, 0xC6, 0x10, 0xEB,
        0xE0, 0x83, 0xC2, 0x10, 0x83, 0xFA, 0x30, 0x72, 0xD4, 0x5F, 0x5E, 0x5D, 0x5B, 0xC2, 0x08, 0x00,
        // The same over the cards of the deck.
        0x53, 0x55, 0x56, 0x57, 0x0F, 0xB7, 0x5C, 0x24, 0x14, 0x31, 0xED, 0xBE, 0x24, 0x58, 0xB8, 0x00,
        0x0F, 0xB7, 0x15, 0x00, 0x59, 0xB8, 0x00, 0xE8, 0x29, 0x00, 0x00, 0x00, 0xBE, 0xC4, 0x58, 0xB8,
        0x00, 0x0F, 0xB7, 0x15, 0x02, 0x59, 0xB8, 0x00, 0xE8, 0x18, 0x00, 0x00, 0x00, 0xBE, 0xE2, 0x58,
        0xB8, 0x00, 0x0F, 0xB7, 0x15, 0x04, 0x59, 0xB8, 0x00, 0xE8, 0x07, 0x00, 0x00, 0x00, 0x89, 0xE8,
        0x5F, 0x5E, 0x5D, 0x5B, 0xC3,
        0x4A, 0x78, 0x12, 0x0F, 0xB7, 0x3E, 0x83, 0xC6, 0x02, 0x52, 0xE8, 0x59, 0xFF, 0xFF, 0xFF, 0x5A,
        0x74, 0xEE, 0x45, 0xEB, 0xEB, 0xC3,
        // The number a slot goes by in deck files and duel records.
        0x0F, 0xB7, 0x44, 0x24, 0x04, 0x3D, 0x2F, 0x09, 0x00, 0x00, 0x72, 0x0D, 0x3D, 0x00, 0x0A, 0x00,
        0x00, 0x77, 0x06, 0x05, 0xD1, 0x02, 0x00, 0x00, 0xC3, 0xE9, 0x08, 0x80, 0x86, 0xFF,
    ];

    // Room for the card slots up to CardSlots.Last.
    internal static readonly SitePatch[] SlotSites =
    [
        // The number of a slot.
        new("card number", 0x402185, "6681FE2F09", "6681FE000A"),
        // The player's cards at the login, put together where they are kept.
        new("own cards, room", 0x6775DA, "B94C020000", "B980020000"),
        new("own cards, start", 0x6775E1, "8DBEF1040000", "8DBEE1110000"),
        new("own cards, last part", 0x6780E0, "8D8EF10C0000", "8D8EE1190000"),
        new("own cards, last length", 0x6780E6, "682F010000", "6800020000"),
        new("own cards, part", 0x6780F9, "8D8432F1040000", "8D8432E1110000"),
        new("own cards, copy", 0x67762A, "81C6F1040000", "81C6E1110000"),
        new("own cards, sum", 0x67764B, "3D2F090000", "3D000A0000"),
        // The player's cards after a trade, put together behind the words the client keeps them in.
        new("kept cards, room", 0x67D791, "B94C020000", "B980020000"),
        new("kept cards, start", 0x67D798, "8DBEDD330000", "BF7019B80090"),
        new("kept cards, last part", 0x683B00, "81C6DD3B0000", "BE7021B80090"),
        new("kept cards, last length", 0x683B06, "682F010000", "6800020000"),
        new("kept cards, part", 0x683B19, "8D9431DD330000", "8D917019B80090"),
        new("kept cards, copy", 0x683B51, "8DB5DD330000", "BE7019B80090"),
        new("kept cards, copied length", 0x683B5D, "B94B020000", "B980020000"),
        new("kept cards, sum", 0x683B80, "3D2F090000", "3D000A0000"),
        // The cards a trade leaves out, the same way, and read from there.
        new("held cards, room", 0x67D816, "B94C020000", "B980020000"),
        new("held cards, start", 0x67D81D, "8DBE0E3D0000", "BF304BB80090"),
        new("held cards, last part", 0x683BD0, "81C60E450000", "BE3053B80090"),
        new("held cards, last length", 0x683BD6, "682F010000", "6800020000"),
        new("held cards, part", 0x683BE9, "8D94310E3D0000", "8D91304BB80090"),
        new("held cards, copy", 0x683C21, "8DB50E3D0000", "BE304BB80090"),
        new("held cards, copied", 0x683C27, "8DBB101B0000", "BF304BB80090"),
        new("held cards, card", 0x683C3C, "8A8C330F1B0000", "8A8E2F4BB80090"),
        new("held cards, count", 0x683C4E, "81FE2F090000", "81FE000A0000"),
        new("held cards, sum", 0x683C66, "3D2F090000", "3D000A0000"),
        // A card that is gained.
        new("pack card", 0x682893, "663D2F09", "663D000A"),
        new("cards after a pack", 0x682925, "81FE2F090000", "81FE000A0000"),
        new("duel card", 0x63DE1E, "663D2F09", "663D000A"),
        new("cards after a duel", 0x63E00C, "81FE2F090000", "81FE000A0000"),
        new("traded card", 0x683E33, "663D2F09", "663D000A"),
        new("bought card", 0x683FA3, "663D2F09", "663D000A"),
        new("code card", 0x684072, "66813B2F09", "66813B000A"),
        new("name of a card", 0x6781D9, "6681F92F09", "6681F9000A"),
        // Every card the player has.
        new("kinds to list", 0x477831, "3DBE17B800", "3D6219B800"),
        new("cards to list", 0x47786A, "81FFBE17B800", "81FF6219B800"),
        new("kinds owned", 0x49E2B6, "3DBE17B800", "3D6219B800"),
        new("any card", 0x49E2DD, "3DBE17B800", "3D6219B800"),
        new("cards in no deck", 0x5FE22D, "3DBE17B800", "3D6219B800"),
        new("all cards", 0x5FE5B4, "3DBE17B800", "3D6019B800"),
        new("lobby card", 0x6951DB, "6681FE2F09", "6681FE000A"),
        new("lobby cards", 0x69521B, "81FFBE17B800", "81FF6019B800"),
        new("room card", 0x6955D4, "6681FE2F09", "6681FE000A"),
        new("room cards", 0x695614, "81FFBE17B800", "81FF6019B800"),
        new("trade kinds", 0x6ACC86, "81F95C120000", "81F900140000"),
        new("trade cards", 0x6ACCE3, "81FF5C120000", "81FF00140000"),
        new("cards shown", 0x69C76B, "3D2F090000", "3D000A0000"),
        new("kinds shown", 0x69C83A, "81F92F090000", "81F9000A0000"),
        new("kinds counted", 0x69DCA2, "81FA2F090000", "81FA000A0000"),
        new("some card", 0x44CA5E, "3D2F090000", "3D000A0000"),
        // The card list, which ends at the last slot in use.
        new("card list total", 0x49E2C4, "8B4C2408C7012E090000C390", "E837BD6F008B4C24088901C3"),
        new("card list length", 0x49E87B, "B82E090000", "E880B76F00"),
        new("card list end", 0x49E8E7, "3DB8240000", "E82DB76F00"),
        new("new cards, room", 0x49E950, "B870120000", "B814140000"),
        new("new cards, copy", 0x49E95E, "B997040000", "B900050000"),
        new("new cards, end", 0x49EA03, "3D5E120000", "3D02140000"),
        new("new cards, room back", 0x49EA25, "81C470120000", "81C414140000"),
        new("deck card", 0x485A36, "3D2F090000", "3D010A0000"),
        new("deck card, last", 0x485A48, "3D2E090000", "3D000A0000"),
        new("deck card, at most", 0x485A4F, "B82E090000", "B8000A0000"),
        new("listed card", 0x493004, "3D2F090000", "3D010A0000"),
        new("listed card, last", 0x493016, "3D2E090000", "3D000A0000"),
        new("listed card, at most", 0x49301D, "B82E090000", "B8000A0000"),
        new("traded entry", 0x6B983A, "3D2F090000", "3D010A0000"),
        new("trade card, last", 0x6BE2AC, "3D2E090000", "3D000A0000"),
        new("trade card, at most", 0x6BE2B3, "B82E090000", "B8000A0000"),
        // Copies of a card in a deck, whichever its picture.
        new("copies in the deck", 0x5FBCE4, "E8A7020000", "E83EE35900"),
        new("copies in the lists", 0x47CCB0, "8B44240456", "E9DAD37100"),
        new("copies among the cards", 0x5FD320, "8B44240456", "E9AACD5900"),
        // The cards of a deck file, each added slot by a number of its own.
        new("saved deck", 0x4512B5, "E8960EFBFF", "E8708E7400"),
        new("saved Fusion Deck", 0x4512FE, "E84D0EFBFF", "E8278E7400"),
        new("saved Side Deck", 0x451347, "E8040EFBFF", "E8DE8D7400"),
        // A card a duel record names by its handle, by the same number.
        new("handle in a record", 0x5F40B2, "E899E0E0FF", "E873605A00"),
        new("handle in a placing record", 0x5F40EF, "E85CE0E0FF", "E836605A00"),
    ];

    internal static void AddCardSlots(PeImage image)
    {
        RequireInChaos(image, SlotsVa, SlotsStub, "card slots");
        PatchSites(image, SlotSites);
    }
}
