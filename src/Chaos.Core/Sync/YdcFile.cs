using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Chaos.Sync;

public enum YdcProblem
{
    None,
    Malformed,
    Header,
    TooBig,
}

public sealed class YdcDeck(ushort[] main, ushort[] fusion, ushort[] side, ushort deckId = 0, byte flags = 0)
{
    public ushort[] Main { get; } = main;
    public ushort[] Fusion { get; } = fusion;
    public ushort[] Side { get; } = side;
    public ushort DeckId { get; } = deckId;
    public byte Flags { get; } = flags;

    public string Hash => Convert.ToHexStringLower(SHA256.HashData(YdcFile.Encode(this)));
}

public static class YdcFile
{
    public const int MainMost = 80;
    public const int FusionMost = 15;
    public const int SideMost = 15;

    public const int Least = 8 + 2 + 2 + 2 + 3;
    public const int Most = 8 + 2 + 2 * MainMost + 2 + 2 * FusionMost + 2 + 2 * SideMost + 3;

    const int HeaderLength = 8;

    public static YdcDeck? Decode(ReadOnlySpan<byte> data, out YdcProblem problem)
    {
        problem = YdcProblem.Malformed;
        if (data.Length < Least)
            return null;
        if (data[0] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 0)
        {
            problem = YdcProblem.Header;
            return null;
        }
        int at = HeaderLength;
        var lists = new ushort[3][];
        int[] most = [MainMost, FusionMost, SideMost];
        for (int list = 0; list < 3; list++)
        {
            if (at + 2 > data.Length)
                return null;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
            at += 2;
            if (at + 2 * count > data.Length)
                return null;
            if (count > most[list])
            {
                problem = YdcProblem.TooBig;
                return null;
            }
            lists[list] = new ushort[count];
            for (int i = 0; i < count; i++, at += 2)
                lists[list][i] = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
        }
        if (data.Length - at != 3)
            return null;
        problem = YdcProblem.None;
        return new YdcDeck(lists[0], lists[1], lists[2], BinaryPrimitives.ReadUInt16LittleEndian(data[at..]), data[at + 2]);
    }

    public static byte[] Encode(YdcDeck deck)
    {
        if (deck.Main.Length > MainMost || deck.Fusion.Length > FusionMost || deck.Side.Length > SideMost)
            throw new ArgumentException("The deck holds more cards than the game can.", nameof(deck));
        var file = new byte[HeaderLength + 6 + 2 * (deck.Main.Length + deck.Fusion.Length + deck.Side.Length) + 3];
        file[0] = 1;
        int at = HeaderLength;
        foreach (var list in new[] { deck.Main, deck.Fusion, deck.Side })
        {
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)list.Length);
            at += 2;
            foreach (ushort card in list)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), card);
                at += 2;
            }
        }
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), deck.DeckId);
        file[at + 2] = deck.Flags;
        return file;
    }

    public static string? HashOf(ReadOnlySpan<byte> data) => Decode(data, out _)?.Hash;
}
