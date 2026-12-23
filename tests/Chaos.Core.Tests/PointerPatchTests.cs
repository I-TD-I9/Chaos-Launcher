using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class PointerPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "51 E8 8A 04 93 FF 85 C0 74 3E 50 FF 15 04 D3 6E 00 3B 04 24 75 31 68 59 8E B9 00 68 4E 8E B9 00 "
        + "FF 15 90 D1 6E 00 50 FF 15 30 D2 6E 00 85 C0 74 16 FF D0 3B 04 24 75 0F 58 59 8B 54 24 08 8B 44 "
        + "24 04 E9 E1 70 9E FF 58 59 33 C0 C2 08 00 55 53 45 52 33 32 2E 64 6C 6C 00 47 65 74 46 6F 72 65 "
        + "67 72 6F 75 6E 64 57 69 6E 64 6F 77 00");

    const uint Stub = 0xB98E00;

    // Address, original bytes, patched bytes, where it goes.
    static readonly (uint Va, byte[] Original, byte[] Patched, uint Target)[] Sites =
    [
        (0x4443EB, Hex("75 31"), Hex("EB 31"), 0x44441E),
        (0x444F95, Hex("75 31"), Hex("EB 31"), 0x444FC8),
        (0x445647, Hex("75 33"), Hex("EB 33"), 0x44567C),
        (0x445C21, Hex("75 33"), Hex("EB 33"), 0x445C56),
        (0x447092, Hex("75 33"), Hex("EB 33"), 0x4470C7),
        (0x447AC2, Hex("75 33"), Hex("EB 33"), 0x447AF7),
        (0x4489EF, Hex("75 33"), Hex("EB 33"), 0x448A24),
        (0x57FF20, Hex("8B 54 24 08 8B 44 24 04"), Hex("E9 DB 8E 61 00 90 90 90"), 0xB98E00),
    ];

    // Branches, decoded from the listing: address, length, target.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB98E01, 5, 0x4C9290), (0xB98E08, 2, 0xB98E48), (0xB98E14, 2, 0xB98E47), (0xB98E2F, 2, 0xB98E47),
        (0xB98E36, 2, 0xB98E47), (0xB98E42, 5, 0x57FF28),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(109, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.PointerGuardStub));
        Assert.Equal(Stub, ClientPatcher.PointerGuardVa);
        // Inside .chaos, after the link routine.
        Assert.True(ClientPatcher.LinkStubVa + (uint)ClientPatcher.LinkStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.ChaosEnd);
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
        Assert.Equal(Sites.Length, ClientPatcher.PointerSites.Length);
        foreach (var ((va, original, bytes, target), site) in Sites.Zip(ClientPatcher.PointerSites))
        {
            Assert.Equal((va, original.Length), (site.Va, site.Patched.Length));
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            if (bytes.Length == 2)
            {
                // The same way, taken every time.
                Assert.Equal((0x75, 0xEB), (original[0], bytes[0]));
                Assert.Equal(original[1], bytes[1]);
                Assert.Equal(target, va + 2 + bytes[1]);
            }
            else
            {
                Assert.Equal(0xE9, bytes[0]);
                Assert.Equal(target, (uint)(va + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
                Assert.All(bytes[5..], b => Assert.Equal(0x90, b));
            }
        }
    }

    [Fact]
    public void GuardEndsWithTheNamesItLooksUp()
    {
        Assert.Equal("USER32.dll\0GetForegroundWindow\0"u8.ToArray(), StubBytes[0x4E..]);
        // Pushed as the two names' addresses.
        Assert.Equal(Hex("68 59 8E B9 00 68 4E 8E B9 00"), StubBytes[0x16..0x20]);
        // The two loads the site replaces, then on to the rest.
        Assert.Equal(Sites[^1].Original, StubBytes[0x3A..0x42]);
    }

    [Fact]
    public void WritesSitesAndStub()
    {
        var before = TestImage.Build();
        var patched = PatchedImage();
        foreach (var (va, original, bytes, _) in Sites)
        {
            Assert.Equal(original, before.AsSpan(TestImage.SiteOffset(va), original.Length).ToArray());
            Assert.Equal(bytes, patched.AsSpan(TestImage.SiteOffset(va), bytes.Length).ToArray());
            // The client's own code after it.
            Assert.Equal(before.AsSpan(TestImage.SiteOffset(va) + bytes.Length, 8).ToArray(),
                         patched.AsSpan(TestImage.SiteOffset(va) + bytes.Length, 8).ToArray());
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
        foreach (var (va, original, _, _) in Sites)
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
        Assert.Throws<PatchException>(() => ClientPatcher.SnapPointer(new PeImage(TestImage.Build())));
        foreach (int at in new[] { 0, 32, StubBytes.Length - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(Stub + (uint)at, [(byte)(StubBytes[at] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.SnapPointer(image));
            foreach (var (va, original, _, _) in Sites)
                Assert.Equal(original, image.Read(va, original.Length).ToArray());
        }
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        foreach (var (va, original, bytes, _) in Sites)
        {
            Assert.Equal(original, retail.Read(va, original.Length).ToArray());
            Assert.Equal(bytes, patched.Read(va, bytes.Length).ToArray());
        }
        Assert.Equal(StubBytes, patched.Read(Stub, StubBytes.Length).ToArray());
        // The duel's test before each corner move.
        foreach (var (va, original, _, _) in Sites.Where(s => s.Original.Length == 2))
            Assert.Equal((0x03, 0x75), (retail.Read(va - 1, 1)[0], original[0]));
    }
}
