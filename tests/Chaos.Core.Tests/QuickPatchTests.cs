using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class QuickPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "8B 44 24 04 50 E8 56 8E 86 FF 83 C4 04 25 FF FF 00 00 3D 3A 07 00 00 74 11 3D 06 08 00 00 74 0A 56 8B "
        + "74 24 08 E9 FB 29 A2 FF B8 02 00 00 00 C3");

    const uint Stub = 0xB992F0;
    const uint Site = 0x5BBD10;
    static readonly byte[] Original = Hex("56 8B 74 24 08");
    static readonly byte[] Patched = Hex("E9 DB D5 5D 00");

    // Branches, decoded from the listing: address, length, target.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB992F5, 5, 0x402150), (0xB99307, 2, 0xB9931A), (0xB9930E, 2, 0xB9931A), (0xB99315, 5, 0x5BBD15),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.QuickStub));
        Assert.Equal(Stub, ClientPatcher.QuickVa);
        // Inside .chaos, after the substitutes.
        Assert.True(ClientPatcher.SubstitutesVa + (uint)ClientPatcher.SubstitutesStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.SlotsVa);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        foreach (var (address, length, target) in Branches)
        {
            int at = (int)(address - Stub);
            int relative = length == 2 ? (sbyte)StubBytes[at + 1]
                                       : BinaryPrimitives.ReadInt32LittleEndian(StubBytes.AsSpan(at + 1));
            Assert.Equal(target, (uint)(address + (uint)length + relative));
        }
    }

    [Fact]
    public void NamesTheTwoMonsters()
    {
        var numbers = new[] { 18, 25 }.Select(at => (ushort)BinaryPrimitives.ReadUInt32LittleEndian(StubBytes.AsSpan(at + 1)));
        Assert.Equal([0x073A, 0x0806], numbers);
        // Both can be clicked face-up as well.
        foreach (ushort number in numbers)
            Assert.Contains((number, CardList.Act), CardListTable.Entries);
    }

    [Fact]
    public void SiteGoesToTheStub()
    {
        var site = Assert.Single(ClientPatcher.QuickSites);
        Assert.Equal(Site, site.Va);
        Assert.Equal(Original, site.Original);
        Assert.Equal(Patched, site.Patched);
        Assert.Equal(0xE9, Patched[0]);
        Assert.Equal(Stub, (uint)(Site + 5 + BinaryPrimitives.ReadInt32LittleEndian(Patched.AsSpan(1))));
        // The two instructions it stands for, before the way back.
        Assert.Equal(Original, StubBytes[32..37]);
    }

    [Fact]
    public void WritesSiteAndStub()
    {
        var before = TestImage.Build();
        var patched = PatchedImage();
        Assert.Equal(Original, before.AsSpan(TestImage.SiteOffset(Site), 5).ToArray());
        Assert.Equal(Patched, patched.AsSpan(TestImage.SiteOffset(Site), 5).ToArray());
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
        var image = TestImage.Build();
        image[TestImage.SiteOffset(Site) + 4] ^= 0x01;
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
    }

    [Fact]
    public void NoSiteWithoutStub()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.AddQuickEffects(new PeImage(TestImage.Build())));
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        Assert.Equal(Original, retail.Read(Site, 5).ToArray());
        Assert.Equal(Patched, patched.Read(Site, 5).ToArray());
        // What follows the site.
        Assert.Equal(Hex("57 56 E8"), retail.Read(0x5BBD15, 3).ToArray());
    }
}
