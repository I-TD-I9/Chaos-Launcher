using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class EffectPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "6A 08 6A 00 E8 F7 BE 8B FF 83 C4 08 66 85 C0 75 05 E9 CA 75 A6 FF 55 56 57 81 EC 00 04 00 00 0F "
        + "B7 C3 50 E8 A8 91 86 FF 50 E8 D2 8F 86 FF 83 C4 08 89 C5 89 E7 BE 08 00 00 00 56 6A 00 E8 BE BE "
        + "8B FF 83 C4 08 0F B7 C0 85 C0 74 26 83 FE 08 74 08 66 C7 07 0A 20 83 C7 02 55 50 57 E8 7F 26 A6 "
        + "FF 83 C4 0C 31 C0 83 C9 FF F2 AE 4F 46 83 FE 0D 72 C8 89 E0 FF B4 24 14 04 00 00 50 E8 5F 75 A6 "
        + "FF 81 C4 08 04 00 00 5F 5E 5D C3 "
        + "83 3D E8 54 B7 00 00 75 0A BF 58 4B 71 00 E9 33 7A A6 FF 68 08 01 00 00 E8 F6 9D B2 FF 83 C4 04 "
        + "85 C0 74 6A 89 C1 0F B6 05 E9 54 B7 00 83 E0 03 FF 34 85 30 92 B9 00 0F B7 05 EA 54 B7 00 48 50 "
        + "0F B6 05 E8 54 B7 00 50 A1 F4 54 B7 00 85 C0 75 05 B8 D0 D5 6E 00 50 E8 49 B9 8A FF 0F B6 0D E9 "
        + "54 B7 00 83 E1 03 8B 0C 8D 20 92 B9 00 89 48 5C 8B 90 FC 00 00 00 3B 90 00 01 00 00 73 0B 8B 7A "
        + "04 89 4F 38 83 C2 10 EB ED E9 85 7C A6 FF E9 7E 7C A6 FF 66 90 "
        + "00 00 80 3F 00 00 A0 3F CD CC AC 3F 00 00 80 3F 8F C2 55 3F BF 93 85 3F 89 41 90 3F 8F C2 55 3F");

    const uint Stub = 0xB99100;
    const uint Lines = 0xB99100, Window = 0xB9918B, Sizes = 0xB99220;

    // Address, original bytes, patched bytes.
    static readonly (uint Va, byte[] Original, byte[] Patched)[] Sites =
    [
        (0x5F752E, Hex("E8 AD 91 00 00"), Hex("E8 CD 1B 5A 00")),
        (0x600BCC, Hex("BF 58 4B 71 00"), Hex("E9 BA 85 59 00")),
    ];

    // Branches, decoded from the listing: address, length, target.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB99104, 5, 0x455000), (0xB9910F, 2, 0xB99116), (0xB99111, 5, 0x6006E0), (0xB99123, 5, 0x4022D0),
        (0xB99129, 5, 0x402100), (0xB9913D, 5, 0x455000), (0xB9914A, 2, 0xB99172), (0xB9914F, 2, 0xB99159),
        (0xB9915C, 5, 0x5FB7E0), (0xB99170, 2, 0xB9913A), (0xB9917C, 5, 0x6006E0), (0xB99192, 2, 0xB9919E),
        (0xB99199, 5, 0x600BD1), (0xB991A3, 5, 0x6C2F9E), (0xB991AD, 2, 0xB99219), (0xB991DA, 2, 0xB991E1),
        (0xB991E2, 5, 0x444B30), (0xB99207, 2, 0xB99214), (0xB99212, 2, 0xB99201), (0xB99214, 5, 0x600E9E),
        (0xB99219, 5, 0x600E9C),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(320, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.EffectsStub));
        Assert.Equal(Stub, ClientPatcher.EffectsVa);
        // Inside .chaos, between the rows and the card slots.
        Assert.True(ClientPatcher.RowsVa + (uint)ClientPatcher.RowsStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.SlotsVa);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        foreach (var (address, length, target) in Branches)
        {
            int at = (int)(address - Stub);
            int relative = length == 2 ? (sbyte)StubBytes[at + 1]
                                       : BinaryPrimitives.ReadInt32LittleEndian(StubBytes.AsSpan(at + length - 4));
            Assert.Equal(target, (uint)(address + (uint)length + relative));
        }
    }

    [Fact]
    public void SitesGoWhereTheyShould()
    {
        Assert.Equal(Sites.Length, ClientPatcher.EffectSites.Length);
        foreach (var ((va, original, bytes), site) in Sites.Zip(ClientPatcher.EffectSites))
        {
            Assert.Equal(va, site.Va);
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            Assert.Equal(original.Length, bytes.Length);
        }
        (byte Opcode, uint Target)[] ways = [(0xE8, Lines), (0xE9, Window)];
        foreach (var ((va, _, bytes), (opcode, target)) in Sites.Zip(ways))
        {
            Assert.Equal(opcode, bytes[0]);
            Assert.Equal(target, (uint)(va + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
        }
        // The text went to the routine that keeps it, and still does.
        Assert.Equal(0x6006E0u, (uint)(Sites[0].Va + 5 + BinaryPrimitives.ReadInt32LittleEndian(Sites[0].Original.AsSpan(1))));
        Assert.Contains(Branches, branch => branch.Target == 0x6006E0);
    }

    [Fact]
    public void TextStaysBetweenTheRowsEnds()
    {
        var sizes = StubBytes.AsSpan((int)(Sizes - Stub));
        float[] scales = [1.0f, 1.25f, 1.35f, 1.0f];
        for (int i = 0; i < scales.Length; i++)
        {
            Assert.Equal(scales[i], BinaryPrimitives.ReadSingleLittleEndian(sizes[(i * 4)..]));
            // A row is 340 wide with ends of 24, the text 350.
            Assert.Equal((int)((340 - 2 * 24) * scales[i]), (int)(350 * BinaryPrimitives.ReadSingleLittleEndian(sizes[(16 + i * 4)..])));
        }
    }

    [Fact]
    public void WritesSitesAndStub()
    {
        var before = TestImage.Build();
        var patched = PatchedImage();
        foreach (var (va, original, bytes) in Sites)
        {
            Assert.Equal(original, before.AsSpan(TestImage.SiteOffset(va), original.Length).ToArray());
            Assert.Equal(bytes, patched.AsSpan(TestImage.SiteOffset(va), bytes.Length).ToArray());
        }
        Assert.Equal(StubBytes, patched.AsSpan(TestImage.ChaosOffset(Stub), StubBytes.Length).ToArray());
    }

    [Fact]
    public void PatchingAgainChangesNothing()
    {
        var once = PatchedImage();
        Assert.Equal(once, ClientPatcher.Patch(once, ServerEndpoints.Public));
    }

    [Fact]
    public void RejectsChangedSite()
    {
        foreach (var (va, original, _) in Sites)
            foreach (var build in new Func<byte[]>[] { () => TestImage.Build(), PatchedImage })
            {
                var image = build();
                image[TestImage.SiteOffset(va) + original.Length - 1] ^= 0x01;
                Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
            }
    }

    [Fact]
    public void NoSiteWithoutStub()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.ListEffects(new PeImage(TestImage.Build())));
        foreach (int at in new[] { 0, StubBytes.Length / 2, StubBytes.Length - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(Stub + (uint)at, [(byte)(StubBytes[at] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.ListEffects(image));
            foreach (var (va, original, _) in Sites)
                Assert.Equal(original, image.Read(va, original.Length).ToArray());
        }
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        foreach (var (va, original, bytes) in Sites)
        {
            Assert.Equal(original, retail.Read(va, original.Length).ToArray());
            Assert.Equal(bytes, patched.Read(va, bytes.Length).ToArray());
        }
        Assert.Equal(StubBytes, patched.Read(Stub, StubBytes.Length).ToArray());
    }
}
