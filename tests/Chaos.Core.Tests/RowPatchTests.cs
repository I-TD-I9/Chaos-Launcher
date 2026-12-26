using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class RowPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "53 57 55 8B 9E 00 01 00 00 3B 9E FC 00 00 00 74 60 8D 4E 48 E8 AA 00 00 00 8B 4E 30 D1 E9 29 C8 "
        + "83 C0 0E 50 8B 7E 38 03 7E 3C 83 EF 04 83 EB 10 89 FD 4F 3B 7E 38 76 38 81 3F 3C 42 52 3E 75 F2 "
        + "C6 45 00 00 8D 47 04 E8 2F 00 00 00 C6 45 00 3C 8B 4B 04 48 88 41 27 40 6B C0 17 29 04 24 FF 34 "
        + "24 6A 00 8B 11 FF 52 0C 3B 9E FC 00 00 00 77 BD 58 5D 5F 5B 8B 4C 24 30 89 F0 C3 "
        + "57 89 C7 68 08 01 00 00 E8 16 A0 B2 FF 83 C4 04 85 C0 74 2C FF 76 5C 6A FF 6A 00 57 89 C1 E8 92 "
        + "BB 8A FF 89 C7 8D 4F 48 E8 1B 00 00 00 50 6A 01 89 F9 8B 07 FF 10 58 31 D2 B9 17 00 00 00 F7 F1 "
        + "83 F8 01 83 D0 00 5F C3 "
        + "83 EC 08 8B 01 FF 50 08 8D 4C 24 04 51 8D 4C 24 04 51 89 C1 8B 00 FF 50 38 8B 44 24 04 83 C4 08 "
        + "C3 "
        + "01 C1 8B 54 24 20 D1 EA 39 D1 7C 0F 0F B6 46 27 6B C0 17 29 C1 39 D1 7D 02 89 D1 8D 44 24 10 C3 "
        + "80 7E 27 00 75 0C 50 57 89 D9 FF 55 4C E9 68 A2 8A FF 50 8B 44 24 0C 8B 48 04 8B 00 83 EC 28 89 "
        + "44 24 20 89 4C 24 24 0F B6 56 27 6B D2 17 01 D1 89 44 24 10 89 4C 24 14 D1 EA 03 54 24 2C 89 54 "
        + "24 1C DB 05 F0 90 B9 00 D8 4E 38 E8 60 AA B2 FF 89 44 24 18 B8 18 00 00 00 89 04 24 83 64 24 04 "
        + "00 8B 4C 24 50 29 C1 89 4C 24 08 8B 4C 24 24 89 4C 24 0C 8B 44 24 28 8B 54 24 2C E8 54 00 00 00 "
        + "8B 44 24 18 89 44 24 10 8B 44 24 24 89 44 24 14 83 24 24 00 C7 44 24 08 18 00 00 00 8B 44 24 28 "
        + "8B 54 24 1C E8 2B 00 00 00 8B 44 24 50 89 44 24 08 83 E8 18 89 04 24 8B 44 24 28 03 44 24 20 2B "
        + "44 24 18 8B 54 24 1C E8 08 00 00 00 83 C4 3C E9 A6 A1 8A FF "
        + "8D 4C 24 04 6A 00 83 C1 10 51 83 E9 10 51 52 50 57 89 D9 FF 55 4C C3 90 "
        + "18 00 00 00");

    const uint Stub = 0xB98F00;
    const uint Rows = 0xB98F00, Pointer = 0xB98FE4, Picture = 0xB99004, End = 0xB990F0;

    // Address, original bytes, patched bytes.
    static readonly (uint Va, byte[] Original, byte[] Patched)[] Sites =
    [
        (0x444D7D, Hex("8B 4C 24 2C 8B C6"), Hex("E8 7E 41 75 00 90")),
        (0x44292C, Hex("C6 46 24 01 88 5E 25 88 5E 26"), Hex("C7 46 24 01 00 00 00 90 90 90")),
        (0x442D19, Hex("03 C8 8D 44 24 0C 89 4C 24 10"), Hex("E8 C6 62 75 00 89 4C 24 10 90")),
        (0x443277, Hex("50 57 8B CB FF 55 4C"), Hex("E9 88 5D 75 00 90 90")),
    ];

    // Branches, decoded from the listing: address, length, target.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB98F0F, 2, 0xB98F71), (0xB98F14, 5, 0xB98FC3), (0xB98F36, 2, 0xB98F70), (0xB98F3E, 2, 0xB98F32),
        (0xB98F47, 5, 0xB98F7B), (0xB98F6E, 2, 0xB98F2D), (0xB98F83, 5, 0x6C2F9E), (0xB98F8D, 2, 0xB98FBB),
        (0xB98F99, 5, 0x444B30), (0xB98FA3, 5, 0xB98FC3), (0xB98FEE, 2, 0xB98FFF), (0xB98FFB, 2, 0xB98FFF),
        (0xB99008, 2, 0xB99016), (0xB99011, 5, 0x44327E), (0xB9904F, 5, 0x6C3AB4), (0xB9907F, 5, 0xB990D8),
        (0xB990A8, 5, 0xB990D8), (0xB990CB, 5, 0xB990D8), (0xB990D3, 5, 0x44327E),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(500, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.RowsStub));
        Assert.Equal(Stub, ClientPatcher.RowsVa);
        // Inside .chaos, between the bullets and the effect window.
        Assert.True(ClientPatcher.BulletVa + (uint)ClientPatcher.BulletStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.EffectsVa);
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
        Assert.Equal(Sites.Length, ClientPatcher.RowSites.Length);
        foreach (var ((va, original, bytes), site) in Sites.Zip(ClientPatcher.RowSites))
        {
            Assert.Equal(va, site.Va);
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            Assert.Equal(original.Length, bytes.Length);
        }
        // The row lines have no code of their own.
        (int Site, byte Opcode, uint Target)[] ways = [(0, 0xE8, Rows), (2, 0xE8, Pointer), (3, 0xE9, Picture)];
        foreach (var (i, opcode, target) in ways)
        {
            var (va, _, bytes) = Sites[i];
            Assert.Equal(opcode, bytes[0]);
            Assert.Equal(target, (uint)(va + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
        }
        Assert.Equal(24, BinaryPrimitives.ReadInt32LittleEndian(StubBytes.AsSpan((int)(End - Stub))));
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
        Assert.Throws<PatchException>(() => ClientPatcher.FitRows(new PeImage(TestImage.Build())));
        foreach (int at in new[] { 0, StubBytes.Length / 2, StubBytes.Length - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(Stub + (uint)at, [(byte)(StubBytes[at] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.FitRows(image));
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
