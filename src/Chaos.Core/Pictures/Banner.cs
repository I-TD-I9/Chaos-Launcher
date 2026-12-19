using System.Buffers.Binary;

namespace Chaos.Pictures;

/// <summary>The gift banner: six files, one per language, that the game reads by name.</summary>
public static class Banner
{
    public const int Size = 77_816;

    const string Letters = "efgijs";

    public static IReadOnlyList<string> Paths { get; } =
        [.. Letters.Select(letter => $"{ArtManifest.CoverFolder}/gift_betatest_{letter}.bmp")];

    public static bool IsBanner(string path) => Paths.Contains(path);

    // Null when a set has all six or none.
    internal static string? Problem(IReadOnlyList<ArtFile> files)
    {
        var banner = files.Where(file => IsBanner(file.Path)).ToList();
        if (banner.Count == 0)
            return null;
        if (banner.Count != Paths.Count)
            return "the banner needs all six files";
        if (banner.Any(file => file.Size != Size))
            return $"banner files are {Size} bytes";
        var covers = files.Where(file => !IsBanner(file.Path)).Select(file => file.Sha256).ToHashSet();
        if (banner.Any(file => covers.Contains(file.Sha256)))
            return "a banner has the hash of a cover";
        return null;
    }

    // The header fields of a 216 x 120, 24 bit picture, read as numbers.
    public static bool HasHeader(ReadOnlySpan<byte> file) =>
        file.Length == Size
        && file[0] == (byte)'B' && file[1] == (byte)'M'
        && U32(file, 2) == Size
        && U32(file, 6) == 0
        && U32(file, 10) == 54
        && U32(file, 14) == 40
        && U32(file, 18) == 216
        && U32(file, 22) == 120
        && U16(file, 26) == 1
        && U16(file, 28) == 24
        && U32(file, 30) == 0
        && file[^2] == 0 && file[^1] == 0;

    static uint U32(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);

    static ushort U16(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt16LittleEndian(file[at..]);
}
