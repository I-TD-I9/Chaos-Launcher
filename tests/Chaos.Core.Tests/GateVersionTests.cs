using System.Text;
using Chaos.Client;

namespace Chaos.Tests;

public class GateVersionTests
{
    const uint Va = 0x7101E0;

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    static string Read(byte[] image) => Encoding.ASCII.GetString(image, TestImage.SiteOffset(Va), 13);

    [Fact]
    public void KeepsTheLength()
    {
        Assert.Equal(13, ClientPatcher.RetailGateVersion.Length);
        Assert.Equal(13, ClientPatcher.GateVersion.Length);
        Assert.Equal("Ver.060110.00", ClientPatcher.RetailGateVersion);
        Assert.Equal("Ver.060110.01", ClientPatcher.GateVersion);
        var site = Assert.Single(ClientPatcher.GateVersionSites);
        Assert.Equal(Va, site.Va);
        Assert.Equal(13, site.Original.Length);
        Assert.Equal(13, site.Patched.Length);
    }

    // The pictures are for the game build, not for the gate.
    [Fact]
    public void BuildVersionStaysTheSame() => Assert.Equal("Ver.060110.00", SupportedClient.Version);

    [Fact]
    public void ReplacesVersion()
    {
        Assert.Equal("Ver.060110.00", Read(TestImage.Build()));
        var patched = PatchedImage();
        Assert.Equal("Ver.060110.01", Read(patched));
        // Only the last character, and nothing around it.
        var retail = TestImage.Build();
        int at = TestImage.SiteOffset(Va);
        Assert.Equal(retail[(at - 16)..at], patched[(at - 16)..at]);
        Assert.Equal(retail[(at + 13)..(at + 29)], patched[(at + 13)..(at + 29)]);
        Assert.Equal(retail[at..(at + 12)], patched[at..(at + 12)]);
    }

    [Fact]
    public void PatchingAgainChangesNothing()
    {
        var once = PatchedImage();
        Assert.Equal(once, ClientPatcher.Patch(once, ServerEndpoints.Public));
    }

    [Theory]
    [InlineData("Ver.060110.02")]
    [InlineData("Ver.051107.00")]
    [InlineData("Ver.060110.0\0")]
    public void RejectsOtherVersion(string version)
    {
        var image = TestImage.Build();
        Encoding.ASCII.GetBytes(version).CopyTo(image, TestImage.SiteOffset(Va));
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        Assert.Equal(ClientPatcher.RetailGateVersion, Encoding.ASCII.GetString(retail.Read(Va, 13)));
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        Assert.Equal(ClientPatcher.GateVersion, Encoding.ASCII.GetString(patched.Read(Va, 13)));
    }
}
