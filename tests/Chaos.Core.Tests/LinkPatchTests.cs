using System.Buffers.Binary;
using System.Text;
using Chaos.Client;

namespace Chaos.Tests;

public class LinkPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    static readonly byte[] Listing = Hex("""
        81ec800000008bc468800000005068bf8db900ff15fcd06e008d48ff83f97f73138bcc5051ffb4248c000000e84fc5a6ff
        83c40c81c480000000e901c3a6ff4348414f535f4c494e4b00
        """);

    const uint Stub = 0xB98D80, Name = 0xB98DBF, Site = 0x6776F6, End = 0xB98DCA, Clamp = 0xB98D2C, Next = 0xB99000;
    const uint Append = 0x605300, EndMessage = 0x6050C0, EnvironmentSlot = 0x6ED0FC;

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void RoutineMatchesListing()
    {
        Assert.Equal(74, Listing.Length);
        Assert.Equal(Convert.ToHexStringLower(Listing), Convert.ToHexStringLower(ClientPatcher.LinkStub));
        Assert.Equal((Stub, Name, Site), (ClientPatcher.LinkStubVa, ClientPatcher.LinkNameVa, ClientPatcher.LinkSiteVa));
        Assert.Equal(End, Stub + (uint)Listing.Length);
        Assert.True(Stub > Clamp);
        Assert.True(End <= Next);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        (uint Address, int Length, uint Target)[] branches =
        [
            (0xB98D9F, 2, 0xB98DB4),
            (0xB98DAC, 5, Append),
            (0xB98DBA, 5, EndMessage),
        ];
        foreach (var (address, length, target) in branches)
        {
            int at = (int)(address - Stub);
            Assert.True(length == 2 || Listing[at] is 0xE8 or 0xE9, $"0x{address:x} is no jump or call");
            int relative = length == 2 ? (sbyte)Listing[at + 1] : BinaryPrimitives.ReadInt32LittleEndian(Listing.AsSpan(at + 1));
            Assert.Equal(target, (uint)(address + (uint)length + relative));
        }
    }

    [Fact]
    public void SiteJumpsToTheRoutine()
    {
        var site = Assert.Single(ClientPatcher.LinkSites);
        Assert.Equal(Site, site.Va);
        Assert.Equal(site.Original.Length, site.Patched.Length);
        Assert.Equal(5, site.Patched.Length);
        Assert.Equal((byte)0xE8, site.Original[0]);
        Assert.Equal((byte)0xE8, site.Patched[0]);
        Assert.Equal(EndMessage, Site + 5 + (uint)BinaryPrimitives.ReadInt32LittleEndian(site.Original.AsSpan(1)));
        Assert.Equal(Stub, Site + 5 + (uint)BinaryPrimitives.ReadInt32LittleEndian(site.Patched.AsSpan(1)));
        Assert.Equal(Hex("e8c5d9f8ff"), site.Original);
        Assert.Equal(Hex("e885165200"), site.Patched);
    }

    [Fact]
    public void AddressesAndSizesBelongTogether()
    {
        Assert.Equal(EnvironmentSlot, BinaryPrimitives.ReadUInt32LittleEndian(Listing.AsSpan(0x15)));
        Assert.Equal(Name, BinaryPrimitives.ReadUInt32LittleEndian(Listing.AsSpan(0x0F)));
        Assert.Equal(0x80, BinaryPrimitives.ReadInt32LittleEndian(Listing.AsSpan(0x02)));
        Assert.Equal(0x80, BinaryPrimitives.ReadInt32LittleEndian(Listing.AsSpan(0x09)));
        Assert.Equal(0x80, BinaryPrimitives.ReadInt32LittleEndian(Listing.AsSpan(0x36)));
        Assert.Equal(0x7F, Listing[0x1E]);
        Assert.Equal(0x80 + 0xC, BinaryPrimitives.ReadInt32LittleEndian(Listing.AsSpan(0x28)));
        Assert.Equal(Stub + 0x3F, Name);
    }

    [Fact]
    public void NameIsTheVariableTheStarterSets()
    {
        Assert.Equal("CHAOS_LINK\0"u8.ToArray(), Listing[0x3F..]);
        Assert.Equal("CHAOS_LINK", ClientPatcher.LinkVariable);
        Assert.Equal(127, ClientPatcher.LinkTicketMost);
        Assert.Equal(ClientPatcher.LinkTicketMost, Listing[0x1E]);
    }

    [Fact]
    public void WritesSiteAndRoutine()
    {
        var patched = PatchedImage();
        var site = ClientPatcher.LinkSites[0];
        Assert.Equal(site.Patched, patched.AsSpan(TestImage.SiteOffset(Site), 5).ToArray());
        Assert.Equal(Listing, patched.AsSpan(TestImage.ChaosOffset(Stub), Listing.Length).ToArray());
    }

    public static TheoryData<int> Places => new() { 0, 4 };

    [Theory]
    [MemberData(nameof(Places))]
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
    public void NoSiteWithoutTheRoutine()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.CarryLinkTicket(new PeImage(TestImage.Build())));
        foreach (uint va in new[] { Stub, Stub + 0x20, End - 12, Name, End - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(va, [(byte)(image.Read(va, 1)[0] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.CarryLinkTicket(image));
            Assert.Equal(ClientPatcher.LinkSites[0].Original, image.Read(Site, 5).ToArray());
        }
    }

    [Fact]
    public void AnotherPatchTwiceChangesNothing()
    {
        var once = PatchedImage();
        Assert.Equal(once, ClientPatcher.Patch(once, ServerEndpoints.Public));
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("1.AbC-d_e.0", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a\"b", false)]
    [InlineData("a=b", false)]
    [InlineData("tab\t", false)]
    [InlineData("\u00e9", false)]
    public void OnlyPlainTicketsFit(string ticket, bool fits) => Assert.Equal(fits, ClientPatcher.IsLinkTicket(ticket));

    [Fact]
    public void TheEdgesOfTheLengthAreOneAndOneTwentySeven()
    {
        Assert.True(ClientPatcher.IsLinkTicket(new string('a', 127)));
        Assert.False(ClientPatcher.IsLinkTicket(new string('a', 128)));
        Assert.False(ClientPatcher.IsLinkTicket(null));
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        Assert.Equal(Hex("e8c5d9f8ff"), retail.Read(Site, 5).ToArray());
        Assert.Equal(Hex("83c40c"), retail.Read(Site + 5, 3).ToArray());
        Assert.Equal(Hex("8b442404"), retail.Read(EndMessage, 4).ToArray());
        Assert.Equal(Hex("8b442404"), retail.Read(Append, 4).ToArray());
        // The import slot leads to the name the routine relies on.
        uint hintName = BinaryPrimitives.ReadUInt32LittleEndian(retail.Read(EnvironmentSlot, 4));
        Assert.Equal("GetEnvironmentVariableA\0", Encoding.ASCII.GetString(retail.Read(retail.ImageBase + hintName + 2, 24)));
        var senders = new[] { 0x6776E4u, 0x67DD00u, 0x689150u };
        foreach (uint va in senders)
            Assert.Equal(Hex("6801300000"), retail.Read(va, 5).ToArray());

        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        Assert.Equal(Hex("e885165200"), patched.Read(Site, 5).ToArray());
        Assert.Equal(Listing, patched.Read(Stub, Listing.Length).ToArray());
        foreach (uint va in senders)
            Assert.Equal(Hex("6801300000"), patched.Read(va, 5).ToArray());
        Assert.Equal(retail.Read(0x67DD00, 0x40).ToArray(), patched.Read(0x67DD00, 0x40).ToArray());
        Assert.Equal(retail.Read(0x689150, 0x40).ToArray(), patched.Read(0x689150, 0x40).ToArray());
    }
}
