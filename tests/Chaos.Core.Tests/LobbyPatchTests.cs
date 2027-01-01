using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class LobbyPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    static readonly byte[] RoutineBytes = Hex("""
        c6413100837c2410237c146681bfca00000001f0740983fe017e04c6413101e98ba7acffc64131000fbf412c3de80300
        007d176681bfca00000001f0741083fe027c07837c2410237d04c6413101e95ca7acffc64610018a4531340188462c84
        c07508c6461100c64612008a452fc3
        """);

    static readonly byte[] NumberBytes = Hex("6681 7d2ce803 7d0a 6820a97100 e96ca4acff 68af88b900 e962a4acff");
    static readonly byte[] RegionBytes = Hex("80792f07 0f850570b0ff 6681792ce803 0f8df96fb0ff e9ed6fb0ff");

    static readonly byte[] EventBytes = Hex("""
        c64131000fbf412c3de80300007d176681bfca00000001f0741083fe027c07837c2410007d04c6413101e980a6acff
        80782f09 0f85cb6fb0ff 6681782ce803 0f8dbf6fb0ff e9b36fb0ff
        80782f08 0f854870b0ff 6681782ce803 0f8d3c70b0ff e93070b0ff
        """);

    const uint Rank1 = 0xB98800, Rank7 = 0xB98824, Fill = 0xB98853;
    const uint Number = 0xB98890, Region = 0xB988B0;
    const uint Rank8 = 0xB98900, Trial = 0xB9892F, Championship = 0xB9894A;

    static readonly byte[] PlateBytes = Hex("""
        807e10000f84e7000000807e2c000f85dd000000
        5389fb909089d9e8c08094ff85c00f85c80000006a2d
        8b04240fb6a81a94b90003461883c0050faf4314034310b99802000029e929e9036e148b537483fa05723942d1ea0faf
        ea8d3c2889d5
        0fb6070fb65702f64374017501926bc0166bd23a01d00fb657016bd27001d0882788670188670201ef4975d4eb51
        8d3c680fb70789c283e21f6bea16c1e805807b74047402d1e889c283e21f6bd27001d5c1e80583e01f6bc03a8d842880
        000000c1e80869d041080000807b7404750669d02104000066891783c7024975b2
        ff0c240f8942ffffff5989d9e8a08094ff
        5b5f5e5d83c414c20800
        1412100f0e0d0c0c0b0a0a0a0a090909090909090909090909090909090909090a0a0a0a0b0b0c0d0e0f10111316
        """);

    static readonly byte[] MenuBytes = Hex("""
        510fb644240850e8d499acff8b0c240fb6442408fec450e8c499acff59c20400
        8b4424243a6131750a518b4c2420e9319bacffe9319bacff
        """);

    const uint Plate = 0xB99320, Insets = 0xB9941A, Menu = 0xB99450, Entry = 0xB99470;

    // Branches, decoded from the listing.
    static readonly (uint Address, int Length, uint Target)[] Branches =
    [
        (0xB98809, 2, 0xB9881F),
        (0xB98814, 2, 0xB9881F),
        (0xB98819, 2, 0xB9881F),
        (0xB9881F, 5, 0x662FAF),
        (0xB98831, 2, 0xB9884A),
        (0xB9883C, 2, 0xB9884E),
        (0xB98841, 2, 0xB9884A),
        (0xB98848, 2, 0xB9884E),
        (0xB9884E, 5, 0x662FAF),
        (0xB98861, 2, 0xB9886B),
        (0xB98896, 2, 0xB988A2),
        (0xB9889D, 5, 0x662D0E),
        (0xB988A7, 5, 0x662D0E),
        (0xB988B4, 6, 0x69F8BF),    // the next record
        (0xB988C0, 6, 0x69F8BF),
        (0xB988C6, 5, 0x69F8B8),
        (0xB9890D, 2, 0xB98926),
        (0xB98918, 2, 0xB9892A),
        (0xB9891D, 2, 0xB98926),
        (0xB98924, 2, 0xB9892A),
        (0xB9892A, 5, 0x662FAF),
        (0xB98933, 6, 0x69F904),
        (0xB9893F, 6, 0x69F904),
        (0xB98945, 5, 0x69F8FD),
        (0xB9894E, 6, 0x69F99C),
        (0xB9895A, 6, 0x69F99C),
        (0xB98960, 5, 0x69F995),
        (0xB99324, 6, 0xB99411),
        (0xB9932E, 6, 0xB99411),
        (0xB9933B, 5, 0x4E1400),    // lock the picture
        (0xB99342, 6, 0xB99410),
        (0xB99373, 2, 0xB993AE),
        (0xB9938B, 2, 0xB9938E),
        (0xB993AA, 2, 0xB99380),
        (0xB993AC, 2, 0xB993FF),
        (0xB993C3, 2, 0xB993C7),
        (0xB993EE, 2, 0xB993F6),
        (0xB993FD, 2, 0xB993B1),
        (0xB99402, 6, 0xB9934A),
        (0xB9940B, 5, 0x4E14B0),    // and unlock it
        (0xB99457, 5, 0x662E30),
        (0xB99467, 5, 0x662E30),
        (0xB99477, 2, 0xB99483),
        (0xB9947E, 5, 0x662FB4),
        (0xB99483, 5, 0x662FB9),    // the next area
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    static byte[] Code(uint address) => address switch
    {
        >= Menu => MenuBytes,
        >= Plate => PlateBytes,
        >= Rank8 => EventBytes,
        >= Region => RegionBytes,
        >= Number => NumberBytes,
        _ => RoutineBytes,
    };

    static uint Base(uint address) =>
        address >= Menu ? Menu : address >= Plate ? Plate : address >= Rank8 ? Rank8 : address >= Region ? Region : address >= Number ? Number : Rank1;

    [Fact]
    public void RoutinesMatchListing()
    {
        Assert.Equal(111, RoutineBytes.Length);
        Assert.Equal(28, NumberBytes.Length);
        Assert.Equal(27, RegionBytes.Length);
        Assert.Equal(101, EventBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(RoutineBytes), Convert.ToHexStringLower(ClientPatcher.LockedLobbyStub));
        Assert.Equal(Convert.ToHexStringLower(NumberBytes), Convert.ToHexStringLower(ClientPatcher.ClosedNumberStub));
        Assert.Equal(Convert.ToHexStringLower(RegionBytes), Convert.ToHexStringLower(ClientPatcher.RegionEffectStub));
        Assert.Equal(Convert.ToHexStringLower(EventBytes), Convert.ToHexStringLower(ClientPatcher.EventLobbyStub));
        Assert.Equal((Rank1, Number, Region), (ClientPatcher.LockedLobbyVa, ClientPatcher.ClosedNumberVa, ClientPatcher.RegionEffectVa));
        Assert.Equal(Rank8, ClientPatcher.EventLobbyVa);
        Assert.True(Rank1 + RoutineBytes.Length <= Number);
        Assert.True(Number + NumberBytes.Length < ClientPatcher.EmptyStringVa);
        Assert.True(ClientPatcher.EmptyStringVa < Region);
        Assert.True(Region + RegionBytes.Length <= 0xB98900);
        // Event routines fit after it, before the title code.
        Assert.True(Rank8 >= 0xB98900);
        Assert.True(Rank8 + EventBytes.Length <= ClientPatcher.OwnTitleNameVa);
        Assert.Equal(RoutineBytes[0x24..0x47], EventBytes[..0x23]);
        Assert.Equal(0x23, RoutineBytes[0x47]);
        Assert.Equal(0x00, EventBytes[0x23]);
        Assert.Equal(RoutineBytes[0x48..0x4F], EventBytes[0x24..0x2B]);
        foreach (var (at, rank) in new[] { (0x2F, 9), (0x4A, 8) })
        {
            Assert.Equal([0x80, 0x78, 0x2F, (byte)rank], EventBytes[at..(at + 4)]);
            Assert.Equal([0x0F, 0x85], EventBytes[(at + 4)..(at + 6)]);
            Assert.Equal([0x66, 0x81, 0x78, 0x2C, 0xE8, 0x03], EventBytes[(at + 10)..(at + 16)]);
            Assert.Equal([0x0F, 0x8D], EventBytes[(at + 16)..(at + 18)]);
            Assert.Equal(0xE9, EventBytes[at + 22]);
        }
        Assert.Equal(Trial, Rank8 + 0x2F);
        Assert.Equal(Championship, Rank8 + 0x4A);
        // The closed number pushes the empty string.
        Assert.Equal(ClientPatcher.EmptyStringVa, BinaryPrimitives.ReadUInt32LittleEndian(NumberBytes.AsSpan(0x13)));
        Assert.Equal(0xF001, BinaryPrimitives.ReadUInt16LittleEndian(RoutineBytes.AsSpan(0x12)));
        Assert.Equal(1000, BinaryPrimitives.ReadInt32LittleEndian(RoutineBytes.AsSpan(0x2D)));
        Assert.Equal(1000, BinaryPrimitives.ReadUInt16LittleEndian(NumberBytes.AsSpan(4)));
        Assert.Equal(1000, BinaryPrimitives.ReadUInt16LittleEndian(RegionBytes.AsSpan(14)));
    }

    [Fact]
    public void PlateRoutinesMatchListing()
    {
        Assert.Equal(296, PlateBytes.Length);
        Assert.Equal(56, MenuBytes.Length);
        Assert.Equal(Convert.ToHexStringLower(PlateBytes), Convert.ToHexStringLower(ClientPatcher.GrayPlateStub));
        Assert.Equal(Convert.ToHexStringLower(MenuBytes), Convert.ToHexStringLower(ClientPatcher.MenuOrderStub));
        Assert.Equal((Plate, Menu), (ClientPatcher.GrayPlateVa, ClientPatcher.MenuOrderVa));
        // After the quick effects, inside .chaos.
        Assert.True(ClientPatcher.QuickVa + (uint)ClientPatcher.QuickStub.Length <= Plate);
        Assert.True(Plate + PlateBytes.Length <= Menu);
        Assert.True(Menu + MenuBytes.Length <= ClientPatcher.SlotsVa);
        // How far in each row of the plate begins, 46 rows from the sixth on.
        Assert.Equal(Insets, BinaryPrimitives.ReadUInt32LittleEndian(PlateBytes.AsSpan(0x30)));
        Assert.Equal(Insets, Plate + 0xFA);
        var insets = PlateBytes[0xFA..];
        Assert.Equal(46, insets.Length);
        Assert.Equal(insets.Length - 1, PlateBytes[0x29]);
        Assert.Equal((20, 9, 22), (insets[0], insets.Min(), insets[^1]));
        Assert.Equal(664, BinaryPrimitives.ReadInt32LittleEndian(PlateBytes.AsSpan(0x42)));
        // Blue, red and green add up to three quarters of the light, in both loops.
        Assert.Equal((22, 58, 112), (PlateBytes[0x70], PlateBytes[0x73], PlateBytes[0x7C]));
        Assert.Equal((22, 112, 58), (PlateBytes[0x9B], PlateBytes[0xAE], PlateBytes[0xB9]));
        Assert.Equal(192, 22 + 58 + 112);
        // The picture comes from edi: by the plate's end the client has written over its argument.
        Assert.Equal([0x53, 0x89, 0xFB], PlateBytes[0x14..0x17]);
        Assert.Equal(Entry, Menu + 0x20);
    }

    [Fact]
    public void BranchesMatchListing()
    {
        foreach (var (address, length, target) in Branches)
        {
            var code = Code(address);
            int at = (int)(address - Base(address));
            int relative = length == 2 ? (sbyte)code[at + 1] : BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + length - 4));
            Assert.Equal(target, (uint)(address + (uint)length + relative));
        }
    }

    [Fact]
    public void SitesJumpToRoutines()
    {
        static ClientPatcher.SitePatch Site(uint va) => ClientPatcher.LobbySites.Single(site => site.Va == va);
        static uint Relative(ClientPatcher.SitePatch site) =>
            site.Va + 5 + (uint)BinaryPrimitives.ReadInt32LittleEndian(site.Patched.AsSpan(1));
        // New slot addresses.
        Assert.Equal(Rank1, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x662FE8).Patched));
        Assert.Equal(Rank7, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x662FF8).Patched));
        Assert.Equal(Rank7, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663000).Patched));
        Assert.Equal(Rank8, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663004).Patched));
        Assert.Equal(Rank7, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663008).Patched));
        // The client's original slot values.
        Assert.Equal(0x662F23u, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x662FE8).Original));
        Assert.Equal(0x662F7Eu, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x662FF8).Original));
        Assert.Equal(0x662F7Eu, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663000).Original));
        Assert.Equal(0x662F97u, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663004).Original));
        Assert.Equal(0x662F7Eu, BinaryPrimitives.ReadUInt32LittleEndian(Site(0x663008).Original));
        Assert.Equal(0xE8, Site(0x662D7F).Patched[0]);
        Assert.Equal(Fill, Relative(Site(0x662D7F)));
        Assert.Equal([0x90, 0x90], Site(0x662D7F).Patched[5..]);
        // The rest are jumps.
        Assert.Equal(0xE9, Site(0x66286C).Patched[0]);
        Assert.Equal(Plate, Relative(Site(0x66286C)));
        Assert.Equal([0x90, 0x90, 0x90, 0x90], Site(0x66286C).Patched[5..]);
        Assert.Equal(0xE9, Site(0x662FAF).Patched[0]);
        Assert.Equal(Entry, Relative(Site(0x662FAF)));
        // The menu's call goes to the routine that calls it twice.
        Assert.Equal(0xE8, Site(0x664528).Patched[0]);
        Assert.Equal(Menu, Relative(Site(0x664528)));
        Assert.Equal(0xE9, Site(0x662D09).Patched[0]);
        Assert.Equal(Number, Relative(Site(0x662D09)));
        Assert.Equal(0xE9, Site(0x69F8B2).Patched[0]);
        Assert.Equal(Region, Relative(Site(0x69F8B2)));
        Assert.Equal(0x90, Site(0x69F8B2).Patched[5]);
        Assert.Equal(0xE9, Site(0x69F8F7).Patched[0]);
        Assert.Equal(Trial, Relative(Site(0x69F8F7)));
        Assert.Equal(0x90, Site(0x69F8F7).Patched[5]);
        Assert.Equal(0xE9, Site(0x69F98F).Patched[0]);
        Assert.Equal(Championship, Relative(Site(0x69F98F)));
        Assert.Equal(0x90, Site(0x69F98F).Patched[5]);
        Assert.Equal([0xC7, 0x40, 0x30, 0xFF, 0x00, 0x00, 0x00], Site(0x67AE15).Patched);
        // The routines rerun the code they replace.
        Assert.Equal(Site(0x662D7F).Original[..4], RoutineBytes[0x53..0x57]);
        Assert.Equal(Site(0x662D7F).Original[4..], RoutineBytes[0x6B..0x6E]);
        Assert.Equal(Site(0x66286C).Original, PlateBytes[0xF1..0xFA]);
        Assert.Equal(Site(0x662FAF).Original, MenuBytes[0x29..0x2E]);
        Assert.Equal(Site(0x662D09).Original, NumberBytes[8..13]);
        Assert.Equal(Site(0x69F8B2).Original[..4], RegionBytes[..4]);
        Assert.Equal(Site(0x69F8F7).Original[..4], EventBytes[0x2F..0x33]);
        Assert.Equal(Site(0x69F98F).Original[..4], EventBytes[0x4A..0x4E]);
        foreach (var site in ClientPatcher.LobbySites)
            Assert.Equal(site.Original.Length, site.Patched.Length);
        Assert.Equal(14, ClientPatcher.LobbySites.Length);
    }

    [Fact]
    public void WritesSitesAndRoutines()
    {
        var patched = PatchedImage();
        foreach (var site in ClientPatcher.LobbySites)
            Assert.Equal(site.Patched, patched.AsSpan(TestImage.SiteOffset(site.Va), site.Patched.Length).ToArray());
        Assert.Equal(RoutineBytes, patched.AsSpan(TestImage.ChaosOffset(Rank1), RoutineBytes.Length).ToArray());
        Assert.Equal(NumberBytes, patched.AsSpan(TestImage.ChaosOffset(Number), NumberBytes.Length).ToArray());
        Assert.Equal(RegionBytes, patched.AsSpan(TestImage.ChaosOffset(Region), RegionBytes.Length).ToArray());
        Assert.Equal(EventBytes, patched.AsSpan(TestImage.ChaosOffset(Rank8), EventBytes.Length).ToArray());
        Assert.Equal(PlateBytes, patched.AsSpan(TestImage.ChaosOffset(Plate), PlateBytes.Length).ToArray());
        Assert.Equal(MenuBytes, patched.AsSpan(TestImage.ChaosOffset(Menu), MenuBytes.Length).ToArray());
        Assert.Equal(0, patched[TestImage.ChaosOffset(ClientPatcher.EmptyStringVa)]);
        Assert.Equal(Rank8, BinaryPrimitives.ReadUInt32LittleEndian(patched.AsSpan(TestImage.SiteOffset(0x663004))));
        Assert.Equal(Rank7, BinaryPrimitives.ReadUInt32LittleEndian(patched.AsSpan(TestImage.SiteOffset(0x663008))));
        Assert.Equal(Hex("e933904f00 90"), patched.AsSpan(TestImage.SiteOffset(0x69F8F7), 6).ToArray());
        Assert.Equal(Hex("e9b68f4f00 90"), patched.AsSpan(TestImage.SiteOffset(0x69F98F), 6).ToArray());
        // Ranks 2, 3, 4 and 6 keep their slots.
        foreach (uint slot in new uint[] { 0x662FEC, 0x662FF0, 0x662FF4, 0x662FFC })
            Assert.Equal(TestImage.Build().AsSpan(TestImage.SiteOffset(slot), 4).ToArray(), patched.AsSpan(TestImage.SiteOffset(slot), 4).ToArray());
    }

    public static TheoryData<uint, int> Places => new()
    {
        { 0x662FE8, 0 },
        { 0x662FF8, 1 },
        { 0x663000, 3 },
        { 0x663004, 0 },
        { 0x663008, 2 },
        { 0x662D7F, 6 },
        { 0x67AE15, 2 },
        { 0x662D09, 0 },
        { 0x69F8B2, 5 },
        { 0x69F8F7, 3 },
        { 0x69F98F, 4 },
        { 0x66286C, 3 },
        { 0x664528, 2 },
        { 0x662FAF, 4 },
    };

    [Theory]
    [MemberData(nameof(Places))]
    public void RejectsChangedSite(uint va, int at)
    {
        var image = TestImage.Build();
        image[TestImage.SiteOffset(va) + at] ^= 0x01;
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
        var patched = PatchedImage();
        patched[TestImage.SiteOffset(va) + at] ^= 0x01;
        Assert.Throws<PatchException>(() => ClientPatcher.Patch(patched, ServerEndpoints.Public));
    }

    [Fact]
    public void NoSitesWithoutRoutines()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.GreyLockedLobbies(new PeImage(TestImage.Build())));
        foreach (uint va in new[] { Rank1 + 0x40, Number + 3, ClientPatcher.EmptyStringVa, Region + 26, Rank8 + 0x23, Trial + 3, Championship + 26,
                                    Plate + 0x14, Insets + 45, Menu + 0x15, Entry + 6 })
        {
            var image = new PeImage(TestImage.Build());
            ClientPatcher.BuildChaosSection(image);
            image.Write(va, [(byte)(image.Read(va, 1)[0] ^ 0x01)]);
            Assert.Throws<PatchException>(() => ClientPatcher.GreyLockedLobbies(image));
        }
    }

    [RetailClientFact]
    public void PatchesRetailClient()
    {
        var retail = new PeImage(File.ReadAllBytes(RetailClient.Path!));
        foreach (var site in ClientPatcher.LobbySites)
            Assert.Equal(site.Original, retail.Read(site.Va, site.Original.Length).ToArray());
        var patched = new PeImage(ClientPatcher.Patch(retail.Bytes, ServerEndpoints.Public));
        foreach (var site in ClientPatcher.LobbySites)
            Assert.Equal(site.Patched, patched.Read(site.Va, site.Patched.Length).ToArray());
        Assert.Equal(RoutineBytes, patched.Read(Rank1, RoutineBytes.Length).ToArray());
        Assert.Equal(NumberBytes, patched.Read(Number, NumberBytes.Length).ToArray());
        Assert.Equal(RegionBytes, patched.Read(Region, RegionBytes.Length).ToArray());
        Assert.Equal(EventBytes, patched.Read(Rank8, EventBytes.Length).ToArray());
        Assert.Equal(PlateBytes, patched.Read(Plate, PlateBytes.Length).ToArray());
        Assert.Equal(MenuBytes, patched.Read(Menu, MenuBytes.Length).ToArray());
        Assert.Equal(0, patched.Read(ClientPatcher.EmptyStringVa, 1)[0]);
        // Every plate keeps the "% 5d" and "%d %c" formats.
        Assert.Equal("% 5d\0"u8.ToArray(), patched.Read(0x71A920, 5).ToArray());
        Assert.Equal("%d %c\0"u8.ToArray(), patched.Read(0x71A928, 6).ToArray());
        // The ways into the end of a plate's draw, and the calls around the menu.
        Assert.Equal(Hex("0f8499030000"), retail.Read(0x6624CD, 6).ToArray());
        Assert.Equal(Hex("746b"), retail.Read(0x6627FF, 2).ToArray());
        // The draw keeps the picture in edi and writes over the argument it came in.
        Assert.Equal(Hex("8b7c2428"), retail.Read(0x66252F, 4).ToArray());
        Assert.Equal(Hex("c744242807000000"), retail.Read(0x662571, 8).ToArray());
        Assert.Equal(Hex("518bce"), retail.Read(0x664525, 3).ToArray());
        Assert.Equal(Hex("8bcee8bce5ffff"), retail.Read(0x66452D, 7).ToArray());
        Assert.Equal(Hex("e857feffff 8b442418"), retail.Read(0x662FB4, 9).ToArray());
        // The picture's lock and unlock.
        Assert.Equal(Hex("83ec6c568bf1"), retail.Read(0x4E1400, 6).ToArray());
        Assert.Equal(Hex("8a412884c0"), retail.Read(0x4E14B0, 5).ToArray());
        Assert.Equal(Hex("6681bfca00000001f0 740d 83fe02 7c12 8b442410 85c0 7c0a"), retail.Read(0x662F97, 24).ToArray());
        // Return targets.
        Assert.Equal(0x51, retail.Read(0x662FAF, 1)[0]);
        foreach (uint next in new uint[] { 0x69F904, 0x69F99C })
            Assert.Equal(Hex("8b54241c"), retail.Read(next, 4).ToArray());
        foreach (uint index in new uint[] { 0x69F8FD, 0x69F995 })
            Assert.Equal(Hex("8a5030"), retail.Read(index, 3).ToArray());
        // Ranks 2, 3, 4 and 6 are unchanged.
        foreach (var (slot, rule) in new[] { (0x662FECu, 0x662F40u), (0x662FF0u, 0x662F57u), (0x662FF4u, 0x662F6Eu), (0x662FFCu, 0x662F7Eu) })
            Assert.Equal(rule, BinaryPrimitives.ReadUInt32LittleEndian(patched.Read(slot, 4)));
    }
}
