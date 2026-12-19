using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class CoverClampTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex("8A 84 29 C0 31 00 00 83 C0 07 3B 87 F4 4C 00 00 72 05 B8 07 00 00 00 E9 A5 A6 B0 FF");

    static readonly byte[] Original = Hex("8A 84 29 C0 31 00 00 83 C0 07");

    static readonly byte[] Patched = Hex("E9 44 59 4F 00 90 90 90 90 90");

    const uint Site = 0x6A33C7, Stub = 0xB98D10, Back = 0x6A33D1;

    // Branches, decoded from the listing.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (Site, 5, Stub),
        (0xB98D20, 2, 0xB98D27),
        (0xB98D27, 5, Back),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(28, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.CoverClampStub));
        Assert.Equal(Stub, ClientPatcher.CoverClampVa);
        Assert.Equal(0xD10u, Stub - ClientPatcher.ChaosVa);
        // Inside .chaos, after the closed plate.
        Assert.True(ClientPatcher.ClosedPlateVa + (uint)ClientPatcher.ClosedPlateStub.Length <= Stub);
        Assert.True(Stub + StubBytes.Length <= ClientPatcher.ChaosEnd);
    }

    [Fact]
    public void StubDoesTheClientsLoadThenBoundsIt()
    {
        // The load and the add the site replaces.
        Assert.Equal(Original, StubBytes[..10]);
        // Compares with the set's own count.
        Assert.Equal([0x3B, 0x87], StubBytes[10..12]);
        Assert.Equal(0x4CF4, BinaryPrimitives.ReadInt32LittleEndian(StubBytes.AsSpan(12)));
        // Skips the fallback, cover 0, when in range.
        Assert.Equal([0x72, 0x05], StubBytes[16..18]);
        Assert.Equal([0xB8], StubBytes[18..19]);
        Assert.Equal(7, BinaryPrimitives.ReadInt32LittleEndian(StubBytes.AsSpan(19)));
        // The add is of the same 7.
        Assert.Equal(7, StubBytes[9]);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        foreach (var (address, length, target) in Branches)
        {
            bool inStub = address >= Stub;
            byte[] code = inStub ? StubBytes : Patched;
            int at = inStub ? (int)(address - Stub) : 0;
            int relative = length == 2 ? (sbyte)code[at + 1] : BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + length - 4));
            Assert.Equal(target, (uint)(address + (uint)length + relative));
        }
    }

    [Fact]
    public void SiteJumpsToStub()
    {
        var site = Assert.Single(ClientPatcher.CoverSites);
        Assert.Equal(Site, site.Va);
        Assert.Equal(Original, site.Original);
        Assert.Equal(Patched, site.Patched);
        Assert.Equal(site.Original.Length, site.Patched.Length);
        // A jump and its padding.
        Assert.Equal(0xE9, site.Patched[0]);
        Assert.All(site.Patched[5..], b => Assert.Equal(0x90, b));
    }

    [Fact]
    public void WritesSiteAndStub()
    {
        var patched = PatchedImage();
        Assert.Equal(Patched, patched.AsSpan(TestImage.SiteOffset(Site), Patched.Length).ToArray());
        Assert.Equal(StubBytes, patched.AsSpan(TestImage.ChaosOffset(Stub), StubBytes.Length).ToArray());
        // The code after the site is the client's own.
        Assert.Equal(TestImage.Build().AsSpan(TestImage.SiteOffset(Site) + 10, 16).ToArray(),
                     patched.AsSpan(TestImage.SiteOffset(Site) + 10, 16).ToArray());
    }

    [Fact]
    public void PatchingAgainChangesNothing()
    {
        var once = PatchedImage();
        Assert.Equal(once, ClientPatcher.Patch(once, ServerEndpoints.Public));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(9)]
    public void RejectsChangedSite(int at)
    {
        var image = TestImage.Build();
        image[TestImage.SiteOffset(Site) + at] ^= 0x01;
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
        var patched = PatchedImage();
        patched[TestImage.SiteOffset(Site) + at] ^= 0x01;
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(patched, ServerEndpoints.Public));
    }

    [Fact]
    public void NoSiteWithoutStub()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.ClampPackCovers(new PeImage(TestImage.Build())));
        foreach (uint va in new[] { Stub, Stub + 11, Stub + 17, Stub + 27 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(va, [(byte)(image.Read(va, 1)[0] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.ClampPackCovers(image));
        }
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        Assert.Equal(Original, retail.Read(Site, 10).ToArray());
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        Assert.Equal(Patched, patched.Read(Site, 10).ToArray());
        Assert.Equal(StubBytes, patched.Read(Stub, StubBytes.Length).ToArray());
        // The offsets the live check reads.
        Assert.Equal(0x2A33C7, patched.Offset(Site, 10));
        Assert.Equal(0x329D10, patched.Offset(Stub, StubBytes.Length));
        // The store of the sprite that follows.
        Assert.Equal(Hex("89 44 24 1C 89 44 24 20"), retail.Read(Back, 8).ToArray());
    }
}
