using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class SlotPatchTests
{
    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    static uint Target(ClientPatcher.SitePatch site, int at = 0) =>
        (uint)(site.Va + at + 5 + BinaryPrimitives.ReadInt32LittleEndian(site.Patched.AsSpan(at + 1)));

    static ClientPatcher.SitePatch Site(uint va) => Assert.Single(ClientPatcher.SlotSites, site => site.Va == va);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(328, ClientPatcher.SlotsStub.Length);
        Assert.Equal("7e7b84b7bdb41cf603f18f74bc9a6067b8f3406ebcac422cd4c125306aedeec5", SupportedClient.Sha256Of(ClientPatcher.SlotsStub));
    }

    [Fact]
    public void SitesKeepTheirLength()
    {
        Assert.Equal(74, ClientPatcher.SlotSites.Length);
        Assert.All(ClientPatcher.SlotSites, site => Assert.Equal(site.Original.Length, site.Patched.Length));
        Assert.Equal(ClientPatcher.SlotSites.Length, ClientPatcher.SlotSites.Select(site => site.Va).Distinct().Count());
    }

    [Fact]
    public void SitesReachTheirRoutines()
    {
        Assert.Equal(0xB9A000u, Target(Site(0x49E2C4)));
        Assert.Equal(0xB9A000u, Target(Site(0x49E87B)));
        Assert.Equal(0xB9A019u, Target(Site(0x49E8E7)));
        Assert.Equal(0xB9A027u, Target(Site(0x5FBCE4)));
        Assert.Equal(0xB9A08Fu, Target(Site(0x47CCB0)));
        Assert.Equal(0xB9A0CFu, Target(Site(0x5FD320)));
        Assert.All(new uint[] { 0x4512B5, 0x4512FE, 0x451347, 0x5F40B2, 0x5F40EF }, va => Assert.Equal(0xB9A12Au, Target(Site(va))));
        // Calls, and jumps in place of whole routines.
        Assert.Equal([0xE8, 0xE8, 0xE8, 0xE8, 0xE9, 0xE9],
                     new uint[] { 0x49E2C4, 0x49E87B, 0x49E8E7, 0x5FBCE4, 0x47CCB0, 0x5FD320 }.Select(va => Site(va).Patched[0]));
    }

    [Fact]
    public void WritesSitesOnce()
    {
        var once = PatchedImage();
        foreach (var site in ClientPatcher.SlotSites)
            Assert.Equal(site.Patched, once.AsSpan(TestImage.SiteOffset(site.Va), site.Patched.Length).ToArray());
        Assert.Equal(once, ClientPatcher.Patch(once, ServerEndpoints.Public));
    }

    [Fact]
    public void RejectsChangedSite()
    {
        foreach (var site in ClientPatcher.SlotSites)
        {
            var image = TestImage.Build();
            image[TestImage.SiteOffset(site.Va) + site.Original.Length - 1] ^= 0x01;
            Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
        }
    }
}
