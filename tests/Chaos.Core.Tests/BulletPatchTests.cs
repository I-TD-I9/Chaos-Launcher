using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class BulletPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "8B 97 94 00 00 00 85 ED 75 1C 8B 87 F4 00 00 00 66 81 78 FE 95 20 75 0E 8B 44 24 60 8D 44 02 FC "
        + "89 87 20 03 00 00 C3");

    const uint Stub = 0xB98E80;
    const uint LineStart = 0x46714B, FirstWord = 0x467190, AfterLineStart = 0x46717E;

    // Address, original bytes, patched bytes.
    static readonly (uint Va, byte[] Original, byte[] Patched)[] Sites =
    [
        (LineStart,
            Hex("8B 87 20 03 00 00 33 ED 3B C5 89 74 24 38 89 6C 24 40 74 1F 8B 97 94 00 00 00 8B 4C 24 5C "
                + "89 AF 20 03 00 00 8D 4C 0A FC 8B 54 24 14 0F AF C8 89 4C 24 20"),
            Hex("31 ED 89 74 24 38 89 6C 24 40 83 FA 01 75 06 89 AF 20 03 00 00 8B 87 20 03 00 00 89 44 24 20 "
                + "EB 12 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90")),
        (FirstWord, Hex("8B 97 94 00 00 00"), Hex("E8 EB 1C 73 00 90")),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(39, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.BulletStub));
        Assert.Equal(Stub, ClientPatcher.BulletVa);
        // Inside .chaos, after the pointer guard.
        Assert.True(ClientPatcher.PointerGuardVa + (uint)ClientPatcher.PointerGuardStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.ChaosEnd);
        // Both branches go to the return.
        Assert.Equal((0x26, 0x26), (0x0A + StubBytes[0x09], 0x18 + StubBytes[0x17]));
        Assert.Equal(0xC3, StubBytes[0x26]);
    }

    [Fact]
    public void SitesGoWhereTheyShould()
    {
        Assert.Equal(Sites.Length, ClientPatcher.BulletSites.Length);
        foreach (var ((va, original, bytes), site) in Sites.Zip(ClientPatcher.BulletSites))
        {
            Assert.Equal(va, site.Va);
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            Assert.Equal(original.Length, bytes.Length);
        }
        var end = Sites[0].Patched;
        Assert.Equal(AfterLineStart, LineStart + (uint)end.Length);
        Assert.Equal(AfterLineStart, LineStart + 0x21 + end[0x20]);
        Assert.All(end[0x21..], b => Assert.Equal(0x90, b));
        var call = Sites[1].Patched;
        Assert.Equal(Stub, (uint)(FirstWord + 5 + BinaryPrimitives.ReadInt32LittleEndian(call.AsSpan(1))));
        // Does first what the call replaces.
        Assert.Equal(Sites[1].Original, StubBytes[..6]);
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
        Assert.Throws<PatchException>(() => ClientPatcher.IndentBullets(new PeImage(TestImage.Build())));
        foreach (int at in new[] { 0, 20, StubBytes.Length - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(Stub + (uint)at, [(byte)(StubBytes[at] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.IndentBullets(image));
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
