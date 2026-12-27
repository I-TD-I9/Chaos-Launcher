using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class SubstitutePatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "3D 81 02 00 00 74 14 3D 00 0A 00 00 74 0D 2D C3 0A 00 00 83 F8 03 72 03 33 C0 C3 B8 01 00 00 00 C3");

    const uint Stub = 0xB992C0;
    const uint Site = 0x59F85A;
    static readonly byte[] Original = Hex("3D 81 02 00 00");
    static readonly byte[] Patched = Hex("E9 61 9A 5F 00");

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    // What the routine answers for a card number above 10Ch.
    static bool Answer(uint number)
    {
        int at = 0;
        bool below = false, equal = false;
        uint eax = number;
        while (true)
            switch (StubBytes[at])
            {
                case 0x3D:
                    equal = eax == BinaryPrimitives.ReadUInt32LittleEndian(StubBytes.AsSpan(at + 1));
                    at += 5;
                    break;
                case 0x2D:
                    eax -= BinaryPrimitives.ReadUInt32LittleEndian(StubBytes.AsSpan(at + 1));
                    at += 5;
                    break;
                case 0x83:
                    Assert.Equal(0xF8, StubBytes[at + 1]);
                    below = eax < StubBytes[at + 2];
                    at += 3;
                    break;
                case 0x74:
                    at += 2 + (equal ? StubBytes[at + 1] : 0);
                    break;
                case 0x72:
                    at += 2 + (below ? StubBytes[at + 1] : 0);
                    break;
                case 0x33:
                    Assert.Equal(Hex("33 C0 C3"), StubBytes[at..(at + 3)]);
                    return false;
                default:
                    Assert.Equal(Hex("B8 01 00 00 00 C3"), StubBytes[at..(at + 6)]);
                    return true;
            }
    }

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.SubstitutesStub));
        Assert.Equal(Stub, ClientPatcher.SubstitutesVa);
        // Inside .chaos, after the joystick.
        Assert.True(ClientPatcher.JoystickVa + (uint)ClientPatcher.JoystickStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.SlotsVa);
    }

    [Fact]
    public void TakesTheFiveMonsters()
    {
        uint[] taken = [.. Enumerable.Range(0x10D, 0x1000).Select(i => (uint)i).Where(Answer)];
        Assert.Equal([0x281u, 0xA00u, 0xAC3u, 0xAC4u, 0xAC5u], taken);
    }

    [Fact]
    public void SiteGoesToTheStub()
    {
        var site = Assert.Single(ClientPatcher.SubstituteSites);
        Assert.Equal(Site, site.Va);
        Assert.Equal(Original, site.Original);
        Assert.Equal(Patched, site.Patched);
        Assert.Equal(0xE9, Patched[0]);
        Assert.Equal(Stub, (uint)(Site + 5 + BinaryPrimitives.ReadInt32LittleEndian(Patched.AsSpan(1))));
        // The compare it stands for comes first.
        Assert.Equal(Original, StubBytes[..5]);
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
        Assert.Throws<PatchException>(() => ClientPatcher.AddSubstitutes(new PeImage(TestImage.Build())));
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        Assert.Equal(Original, retail.Read(Site, 5).ToArray());
        Assert.Equal(Patched, patched.Read(Site, 5).ToArray());
        // No, where the first compare used to go.
        Assert.Equal(Hex("33 C0 C3"), retail.Read(0x59F861, 3).ToArray());
    }
}
