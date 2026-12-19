using System.Security.Cryptography;

namespace Chaos.Pictures;

/// <summary>The game's own list, known by size and hash.</summary>
public readonly record struct CoverStock(int Size, string Sha256);

/// <summary>Checks a cover list before the game is given it.</summary>
public static class CoverList
{
    public const int MinLines = 41;
    public const int MaxLines = 263;

    public static readonly CoverStock Stock = new(691, "b63da8fd3d071a2e08dfed523de88cc398638cb4e87beced61f288a4e60e6f5c");

    // Must start with the game's list and be a size the game copes with.
    public static bool Accepts(ReadOnlySpan<byte> list, CoverStock stock)
    {
        if (list.Length < stock.Size
            || Convert.ToHexStringLower(SHA256.HashData(list[..stock.Size])) != stock.Sha256)
            return false;
        int lines = Count(list);
        return lines is >= MinLines and <= MaxLines;
    }

    // Lines the game counts: not empty and not a comment.
    public static int Count(ReadOnlySpan<byte> list)
    {
        int count = 0;
        foreach (var range in list.Split((byte)'\n'))
        {
            var line = list[range];
            if (line.Length > 0 && line[^1] == '\r')
                line = line[..^1];
            if (line.Length > 0 && !line.StartsWith("//"u8))
                count++;
        }
        return count;
    }
}
