namespace Chaos.Client;

public static partial class ClientPatcher
{
    internal const uint SubstitutesVa = 0xB992C0;

    // The game knew the first four monsters that stand in for a fusion material. King of the Swamp and the
    // three Hex-Sealed Fusions do too.
    internal static ReadOnlySpan<byte> SubstitutesStub =>
    [
        0x3D, 0x81, 0x02, 0x00, 0x00,
        0x74, 0x14,
        0x3D, 0x00, 0x0A, 0x00, 0x00,
        0x74, 0x0D,
        0x2D, 0xC3, 0x0A, 0x00, 0x00,
        0x83, 0xF8, 0x03,
        0x72, 0x03,
        0x33, 0xC0,
        0xC3,

        0xB8, 0x01, 0x00, 0x00, 0x00,
        0xC3,
    ];

    internal static readonly SitePatch[] SubstituteSites =
    [
        new("fusion substitutes", 0x59F85A, "3D81020000", "E9619A5F00"),
    ];

    internal static void AddSubstitutes(PeImage image)
    {
        RequireInChaos(image, SubstitutesVa, SubstitutesStub, "fusion substitutes");
        PatchSites(image, SubstituteSites);
    }
}
