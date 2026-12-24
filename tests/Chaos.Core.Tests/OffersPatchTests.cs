using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class OffersPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "83 F8 49 74 0E 83 F8 3B 0F 87 98 EF A5 FF E9 84 EF A5 FF 8B 35 78 5A 72 00 8B B6 E8 0F 00 00 81 "
        + "C6 B4 05 00 00 BF 00 31 B9 00 B9 08 00 00 00 F3 A5 F6 05 26 91 B8 00 02 75 07 80 25 26 91 B8 00 "
        + "FE E9 D3 0D A6 FF 6A 01 E8 19 00 00 00 8A 0D 26 91 B8 00 C3 6A 02 EB 02 6A 04 E8 07 00 00 00 8A "
        + "1D 26 91 B8 00 C3 51 52 8A 4C 24 0C 84 0D 02 31 B9 00 0F 84 B3 00 00 00 8B 0D 0C 5B B8 00 8B 15 "
        + "08 5B B8 00 83 FA 0B 77 40 72 3A 83 F9 20 0F 83 97 00 00 00 BA 0C 31 B9 00 E8 92 00 00 00 75 03 "
        + "83 E0 FE BA 10 31 B9 00 E8 83 00 00 00 75 03 83 E0 EF BA 14 31 B9 00 E8 74 00 00 00 75 5E 25 FF "
        + "F3 FF FF EB 57 01 D1 EB 02 89 D1 F6 05 04 5B B8 00 01 75 45 83 F9 05 73 3B BA 18 31 B9 00 E8 4D "
        + "00 00 00 75 03 83 E0 FD 83 C1 05 E8 40 00 00 00 75 03 83 E0 DF 83 C1 05 E8 33 00 00 00 75 03 83 "
        + "E0 BF 83 E9 0A BA 1A 31 B9 00 E8 21 00 00 00 75 03 83 E0 FB 83 C1 20 EB 03 83 C1 30 BA 04 31 B9 "
        + "00 E8 0A 00 00 00 75 03 83 E0 F7 5A 59 C2 04 00 50 51 89 C8 C1 E8 03 0F B6 04 02 83 E1 07 D3 E8 "
        + "A8 01 59 58 C3");

    static readonly byte[] PickBytes = Hex(
        "F6 05 02 31 B9 00 08 74 44 51 52 8B 0D 0C 5B B8 00 8B 15 08 5B B8 00 83 FA 0B 77 2F 72 10 83 F9 "
        + "20 73 28 F6 05 04 5B B8 00 01 75 1F EB 11 01 D1 F6 05 04 5B B8 00 01 74 03 83 C1 10 83 C1 20 BA "
        + "04 31 B9 00 E8 87 FF FF FF 75 07 5A 59 E9 4E 63 88 FF 5A 59 58 31 C0 C3");

    const uint Stub = 0xB98400;
    const uint Pick = 0xB98560;

    // Address, original bytes, patched bytes, where it goes.
    static readonly (uint Va, byte[] Original, byte[] Patched, uint Target)[] Sites =
    [
        (0x5F7392, Hex("83 F8 3B 77 0F"), Hex("E9 69 10 5A 00"), 0xB98400),
        (0x5E4FE3, Hex("8A 0D 26 91 B8 00"), Hex("E8 5E 34 5B 00 90"), 0xB98446),
        (0x5DBC4B, Hex("8A 1D 26 91 B8 00"), Hex("E8 04 C8 5B 00 90"), 0xB98454),
        (0x5F5902, Hex("8A 1D 26 91 B8 00"), Hex("E8 51 2B 5A 00 90"), 0xB98458),
        (0x5EAB20, Hex("E8 DB 3D E3 FF"), Hex("E8 3B DA 5A 00"), 0xB98560),
    ];

    // Branches, decoded from the listing: address, length, target.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB98403, 2, 0xB98413), (0xB98408, 6, 0x5F73A6), (0xB9840E, 5, 0x5F7397), (0xB98438, 2, 0xB98441),
        (0xB98441, 5, 0x5F9219), (0xB98448, 5, 0xB98466), (0xB98456, 2, 0xB9845A), (0xB9845A, 5, 0xB98466),
        (0xB98472, 6, 0xB9852B), (0xB98487, 2, 0xB984C9), (0xB98489, 2, 0xB984C5), (0xB9848E, 6, 0xB9852B),
        (0xB98499, 5, 0xB98530), (0xB9849E, 2, 0xB984A3), (0xB984A8, 5, 0xB98530), (0xB984AD, 2, 0xB984B2),
        (0xB984B7, 5, 0xB98530), (0xB984BC, 2, 0xB9851C), (0xB984C3, 2, 0xB9851C), (0xB984C7, 2, 0xB984CB),
        (0xB984D2, 2, 0xB98519), (0xB984D7, 2, 0xB98514), (0xB984DE, 5, 0xB98530), (0xB984E3, 2, 0xB984E8),
        (0xB984EB, 5, 0xB98530), (0xB984F0, 2, 0xB984F5), (0xB984F8, 5, 0xB98530), (0xB984FD, 2, 0xB98502),
        (0xB9850A, 5, 0xB98530), (0xB9850F, 2, 0xB98514), (0xB98517, 2, 0xB9851C), (0xB98521, 5, 0xB98530),
        (0xB98526, 2, 0xB9852B),
    ];

    static readonly (uint Address, int Length, uint Target)[] PickBranches =
    [
        (0xB98567, 2, 0xB985AD), (0xB9857A, 2, 0xB985AB), (0xB9857C, 2, 0xB9858E), (0xB98581, 2, 0xB985AB),
        (0xB9858A, 2, 0xB985AB), (0xB9858C, 2, 0xB9859F), (0xB98597, 2, 0xB9859C), (0xB985A4, 5, 0xB98530),
        (0xB985A9, 2, 0xB985B2), (0xB985AD, 5, 0x41E900),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(325, StubBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.OffersStub));
        Assert.Equal(Stub, ClientPatcher.OffersTakeVa);
        Assert.Equal(88, PickBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(PickBytes), Convert.ToHexStringLower(ClientPatcher.PickStub));
        Assert.Equal(Pick, ClientPatcher.PickVa);
        // Between the start of .chaos and the lobbies.
        Assert.True(Stub + (uint)StubBytes.Length <= Pick);
        Assert.True(Pick + (uint)PickBytes.Length <= ClientPatcher.LockedLobbyVa);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        foreach (var (start, code, branches) in new[] { (Stub, StubBytes, Branches), (Pick, PickBytes, PickBranches) })
            foreach (var (address, length, target) in branches)
            {
                int at = (int)(address - start);
                int relative = length == 2 ? (sbyte)code[at + 1]
                                           : BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + length - 4));
                Assert.Equal(target, (uint)(address + (uint)length + relative));
            }
    }

    [Fact]
    public void SitesReachTheirEntries()
    {
        uint[] entries = [ClientPatcher.OffersTakeVa, ClientPatcher.OffersMenusVa, ClientPatcher.OffersWindowVa, ClientPatcher.OffersPromptVa,
                          ClientPatcher.PickVa];
        Assert.Equal(entries, Sites.Select(s => s.Target));
        Assert.Equal(Sites.Length, ClientPatcher.OffersSites.Length);
        foreach (var ((va, original, bytes, target), site) in Sites.Zip(ClientPatcher.OffersSites))
        {
            Assert.Equal((va, original.Length), (site.Va, site.Patched.Length));
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            // A jump into the records, a call from each of the labels and from the picks.
            Assert.Equal(va == 0x5F7392 ? 0xE9 : 0xE8, bytes[0]);
            Assert.Equal(target, (uint)(va + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
            Assert.All(bytes[5..], b => Assert.Equal(0x90, b));
        }
    }

    [Fact]
    public void KeepsTheReadsItReplaces()
    {
        // The menus' read, and the one the window and the prompt share.
        foreach (var (entry, site) in new[] { (0x4D, 1), (0x5F, 2), (0x5F, 3) })
            Assert.Equal(Sites[site].Original, StubBytes[entry..(entry + 6)]);
    }

    [Fact]
    public void DataReachesTheRecord()
    {
        Assert.Equal(ClientPatcher.TitlesStateVa + (uint)ClientPatcher.TitlesStateLength, ClientPatcher.OffersStateVa);
        Assert.Equal(0xB93120u, ClientPatcher.OwnDataEnd);
        var patched = new PeImage(PatchedImage());
        Assert.Equal(0xB93120u, patched.ImageBase + TestImage.DataRva + patched.GetSection(".data").VirtualSize);
        // An earlier launcher's end is moved on.
        var earlier = TestImage.Build();
        BinaryPrimitives.WriteUInt32LittleEndian(earlier.AsSpan(TestImage.DataVirtualSizeOffset), 0xB93100 - 0x400000 - TestImage.DataRva);
        var again = new PeImage(ClientPatcher.Patch(earlier, ServerEndpoints.Public));
        Assert.Equal(0xB93120u, again.ImageBase + TestImage.DataRva + again.GetSection(".data").VirtualSize);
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
        Assert.Equal(PickBytes, patched.AsSpan(TestImage.ChaosOffset(Pick), PickBytes.Length).ToArray());
    }

    [Fact]
    public void AddsThePicksToAnEarlierClient()
    {
        // As 0.12.0 left it.
        var earlier = new PeImage(PatchedImage());
        earlier.Write(0x5EAB20, Sites[4].Original);
        earlier.Write(Pick, new byte[PickBytes.Length]);
        Assert.Equal(PatchedImage(), ClientPatcher.Patch(earlier.Bytes, ServerEndpoints.Public));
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
        Assert.Throws<PatchException>(() => ClientPatcher.HoldOffers(new PeImage(TestImage.Build())));
        foreach (int at in new[] { 0, 102, StubBytes.Length - 1 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(Stub + (uint)at, [(byte)(StubBytes[at] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.HoldOffers(image));
            foreach (var (va, original, _, _) in Sites)
                Assert.Equal(original, image.Read(va, original.Length).ToArray());
        }
        var pick = new PeImage(TestImage.Build());
        ClientPatcher.BuildChaosSection(pick);
        pick.Write(Pick + 40, [(byte)(PickBytes[40] ^ 0x01)]);
        Assert.Throws<PatchException>(() => ClientPatcher.HoldOffers(pick));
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
        Assert.Equal(PickBytes, patched.Read(Pick, PickBytes.Length).ToArray());
        // The labels are worked out right before each read.
        foreach (var (call, target) in new[] { (0x5E4FDEu, 0x5E5030u), (0x5DBC46u, 0x5DAFE0u), (0x5F58FDu, 0x5F5680u) })
        {
            var bytes = patched.Read(call, 5).ToArray();
            Assert.Equal(0xE8, bytes[0]);
            Assert.Equal(target, (uint)(call + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
        }
    }
}
