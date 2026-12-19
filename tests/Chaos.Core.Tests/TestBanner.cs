using System.Buffers.Binary;

namespace Chaos.Tests;

// A made-up banner: the right header and pixels of no picture.
static class TestBanner
{
    public const int Size = 77_816;

    // Where each header field sits, how wide it is and what it holds. The server checks the same
    // numbers in ygoserver/covers.py (its banner_problem); a change here goes there too.
    public static readonly (string Name, int At, int Width, long Value)[] Fields =
    [
        ("BM", 0, 2, 0x4D42),
        ("file size", 2, 4, 77_816),
        ("reserved", 6, 4, 0),
        ("pixel offset", 10, 4, 54),
        ("header size", 14, 4, 40),
        ("width", 18, 4, 216),
        ("height", 22, 4, 120),
        ("planes", 26, 2, 1),
        ("bit count", 28, 2, 24),
        ("compression", 30, 4, 0),
        ("padding", Size - 2, 2, 0),
    ];

    public static byte[] Make(int seed = 1)
    {
        var file = new byte[Size];
        for (int i = 54; i < Size - 2; i++)
            file[i] = (byte)(i * seed + seed);
        foreach (var (_, at, width, value) in Fields)
            Put(file, at, width, value);
        return file;
    }

    public static void Put(byte[] file, int at, int width, long value)
    {
        if (width == 2)
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), (uint)value);
    }

    // The six names a set holds it under.
    public static readonly string[] Paths =
        [.. "efgijs".Select(letter => $"data/y/online/result/gift_betatest_{letter}.bmp")];
}
