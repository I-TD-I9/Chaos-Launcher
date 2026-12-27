using System.Buffers.Binary;
using System.Text;
using Chaos.Client;

namespace Chaos.Tests;

static class TestImage
{
    public const int PeOffset = 0x80;
    public const int UpdaterRaw = 0x800;
    public const int RegistryRaw = 0x3800;
    public const int CodeRaw = 0x4800;
    public const int DataRaw = 0x5800;
    public const int DirectDrawRaw = 0x6800;
    public const int ActivationRaw = 0x7800;
    public const int TextRaw = 0x8800;
    public const int ListsRaw = 0x9800;
    public const int LobbyRaw = 0x10800;
    public const int RegionRaw = 0x27800;
    public const int LinksRaw = RegionRaw + RegionSize;
    public const int BoxesRaw = LinksRaw + LinksSize;
    public const int PointerRaw = BoxesRaw + BoxesSize;
    public const int RecordsRaw = PointerRaw + PointerSize;
    public const int PicksRaw = RecordsRaw + RecordsSize;
    public const int LinesRaw = PicksRaw + PicksSize;
    public const int SummonRaw = LinesRaw + LinesSize;
    public const int PlacesRaw = SummonRaw + SummonSize;
    public const int WindowsRaw = PlacesRaw + PlacesSize;
    public const int SlotsRaw = WindowsRaw + WindowsSize;
    public const int ResourceRaw = SlotsRaw + SlotsSize;
    public const int Length = ResourceRaw + 0x400;
    public const uint UpdaterRva = 0x14000;
    public const int UpdaterSize = 0x3000;
    public const uint RegistryRva = 0xA4000;
    public const uint CodeRva = 0x27A000;
    public const uint DataRva = 0x31E000;
    public const uint DataVirtualSize = 0xB93070 - 0x400000 - DataRva;
    public const uint DirectDrawRva = 0xDB000;
    public const uint ActivationRva = 0x1E2000;
    public const uint TextRva = 0x2EC000;
    public const uint LobbyRva = 0x262000;
    public const int LobbySize = 0x17000;
    public const uint RegionRva = 0x29F000;
    // Up to the page of the pack screen.
    public const int RegionSize = 0x5000;
    // From the gate version to the last web link.
    public const uint LinksRva = 0x310000;
    public const int LinksSize = 0xC000;
    // The duel's boxes, the joystick and the pointer, and the records with the chain prompt.
    public const uint BoxesRva = 0x3F000;
    public const int BoxesSize = 0xA000;
    public const uint PointerRva = 0x17C000;
    public const int PointerSize = 0x4000;
    public const uint RecordsRva = 0x1F5000;
    public const int RecordsSize = 0x3000;
    // The card of a pick.
    public const uint PicksRva = 0x1EA000;
    public const int PicksSize = 0x1000;
    // The lines of a card's text.
    public const uint LinesRva = 0x67000;
    public const int LinesSize = 0x1000;
    // The pick of a summon from the hand.
    public const uint SummonRva = 0x1CC000;
    public const int SummonSize = 0x1000;
    // The picks on the field alone.
    public const uint PlacesRva = 0x1DA000;
    public const int PlacesSize = 0x1000;
    // The window over a card's effects.
    public const uint WindowsRva = 0x200000;
    public const int WindowsSize = 0x1000;
    public const uint ResourceRva = 0x794000;
    public const uint ResourceVirtualSize = 0x32E0;

    public const uint SectionAlignment = 0x1000;
    public const uint FileAlignment = 0x200;
    public const uint SizeOfHeaders = 0x800;
    public const uint SizeOfImage = 0x798000;
    public const uint SizeOfCode = 0x9000;
    public const int SectionCount = 40;

    // Code sections holding the card list sites, in whole pages.
    static readonly (uint Rva, int Raw, int Size)[] ListSections =
    [
        (0x19E000, ListsRaw, 0x2000),
        (0x1DB000, ListsRaw + 0x2000, 0x1000),
        (0x1BB000, ListsRaw + 0x3000, 0x2000),
        (0x1E4000, ListsRaw + 0x5000, 0x2000),
    ];

    // Code sections holding the card slot sites, in whole pages.
    static readonly (uint Rva, int Size)[] SlotPages =
    [
        (0x2000, 0x1000), (0x4C000, 0x1000), (0x51000, 0x1000), (0x77000, 0x6000), (0x85000, 0x1000), (0x93000, 0x1000),
        (0x9E000, 0x1000), (0x1F4000, 0x1000), (0x1FB000, 0x4000), (0x23D000, 0x2000), (0x27D000, 0x1000), (0x282000, 0x3000),
        (0x295000, 0x1000), (0x29C000, 0x2000), (0x2AC000, 0x1000), (0x2B9000, 0x1000), (0x2BE000, 0x1000),
    ];

    public const int SlotsSize = 0x1D000;

    static readonly (uint Rva, int Raw, int Size)[] SlotSections =
        [.. SlotPages.Select((page, i) => (page.Rva, SlotsRaw + SlotPages.Take(i).Sum(before => before.Size), page.Size))];

    public static readonly (uint Va, byte[] Bytes)[] ListSites =
    [
        (0x59EFE0, [0x56, 0x8B, 0x74, 0x24, 0x08]),
        (0x59F460, [0x8B, 0x44, 0x24, 0x04, 0x50]),
        (0x59E5A0, [0x8B, 0x44, 0x24, 0x04, 0x50]),
        (0x59F510, [0x56, 0x8B, 0x74, 0x24, 0x08]),
        (0x5DB110, [0x8B, 0x4C, 0x24, 0x0C, 0x56]),
        (0x5BC863, [0x66, 0x8B, 0x17, 0x52, 0xE8, 0xE4, 0x58, 0xE4, 0xFF]),
        (0x5E5355, [0x8B, 0x7C, 0x24, 0x1C, 0x57]),
        (0x5E53FF, [0x3D, 0xF0, 0x05, 0x00, 0x00, 0x75, 0x47]),
        (0x5E5390, [0xBB, 0x00, 0x0C, 0x00, 0x00]),
    ];

    public static readonly (uint Va, byte[] Bytes)[] ChaosSites =
    [
        (0x662FE8, [0x23, 0x2F, 0x66, 0x00]),
        (0x662FF8, [0x7E, 0x2F, 0x66, 0x00]),
        (0x663000, [0x7E, 0x2F, 0x66, 0x00]),
        (0x663004, [0x97, 0x2F, 0x66, 0x00]),
        (0x663008, [0x7E, 0x2F, 0x66, 0x00]),
        (0x662D7F, [0xC6, 0x46, 0x10, 0x01, 0x8A, 0x45, 0x2F]),
        (0x66252B, [0x8B, 0x6C, 0x24, 0x2C, 0x8B, 0x7C, 0x24, 0x28]),
        (0x67AE15, [0x88, 0x48, 0x30, 0x66, 0x89, 0x58, 0x32]),
        (0x662D09, [0x68, 0x20, 0xA9, 0x71, 0x00]),
        (0x69F8B2, [0x80, 0x79, 0x2F, 0x07, 0x75, 0x07]),
        (0x69F8F7, [0x80, 0x78, 0x2F, 0x09, 0x75, 0x07]),
        (0x69F98F, [0x80, 0x78, 0x2F, 0x08, 0x75, 0x07]),
        (0x662558, [0x8B, 0xCF, 0x50, 0xFF, 0x52, 0x20]),
        (0x6625F6, [0x8B, 0xCF, 0xFF, 0x52, 0x18]),
        (0x662C85, [0x68, 0x28, 0xA9, 0x71, 0x00]),
        (0x66DAAF, [0xBF, 0xA4, 0xB1, 0x71, 0x00]),
        (0x66DACF, [0x68, 0xA4, 0xB1, 0x71, 0x00]),
        (0x67826B, [0x33, 0xF6, 0xB8, 0x20, 0xB6, 0x71, 0x00]),
        (0x6783B7, [0x25, 0xFF, 0xFF, 0x00, 0x00]),
        (0x6776F6, [0xE8, 0xC5, 0xD9, 0xF8, 0xFF]),
        (0x6A33C7, [0x8A, 0x84, 0x29, 0xC0, 0x31, 0x00, 0x00, 0x83, 0xC0, 0x07]),
        (0x5F7392, [0x83, 0xF8, 0x3B, 0x77, 0x0F]),
        (0x5E4FE3, [0x8A, 0x0D, 0x26, 0x91, 0xB8, 0x00]),
        (0x5DBC4B, [0x8A, 0x1D, 0x26, 0x91, 0xB8, 0x00]),
        (0x5F5902, [0x8A, 0x1D, 0x26, 0x91, 0xB8, 0x00]),
        (0x5EAB20, [0xE8, 0xDB, 0x3D, 0xE3, 0xFF]),
        (0x43F80E, [0x0F, 0x8E, 0x3F, 0x01, 0x00, 0x00]),
        (0x5CC132, [0x8B, 0x0D, 0x04, 0x5B, 0xB8, 0x00]),
        (0x5CC15B, [0x66, 0x85, 0xC0, 0x66, 0xA3, 0x28, 0x91, 0xB8, 0x00]),
        (0x5DBBFC, [0x8B, 0x35, 0x08, 0x5B, 0xB8, 0x00]),
        (0x5F58B2, [0x8B, 0x35, 0x08, 0x5B, 0xB8, 0x00]),
        (0x5DA9EC, [0x68, 0x00, 0x00, 0xFF, 0x00]),
        (0x5DA80D, [0x68, 0xFF, 0x00, 0xFF, 0x00]),
        (0x5DA8D2, [0x68, 0xFF, 0x00, 0xFF, 0x00]),
        (0x46714B, Convert.FromHexString("8B872003000033ED3BC589742438896C2440741F8B97940000008B4C245C89AF2003"
            + "00008D4C0AFC8B5424140FAFC8894C2420")),
        (0x467190, [0x8B, 0x97, 0x94, 0x00, 0x00, 0x00]),
        (0x4443EB, [0x75, 0x31]),
        (0x444F95, [0x75, 0x31]),
        (0x445647, [0x75, 0x33]),
        (0x445C21, [0x75, 0x33]),
        (0x447092, [0x75, 0x33]),
        (0x447AC2, [0x75, 0x33]),
        (0x4489EF, [0x75, 0x33]),
        (0x57FF20, [0x8B, 0x54, 0x24, 0x08, 0x8B, 0x44, 0x24, 0x04]),
        (0x444D7D, [0x8B, 0x4C, 0x24, 0x2C, 0x8B, 0xC6]),
        (0x44292C, [0xC6, 0x46, 0x24, 0x01, 0x88, 0x5E, 0x25, 0x88, 0x5E, 0x26]),
        (0x442D19, [0x03, 0xC8, 0x8D, 0x44, 0x24, 0x0C, 0x89, 0x4C, 0x24, 0x10]),
        (0x443277, [0x50, 0x57, 0x8B, 0xCB, 0xFF, 0x55, 0x4C]),
        (0x5F752E, [0xE8, 0xAD, 0x91, 0x00, 0x00]),
        (0x600BCC, [0xBF, 0x58, 0x4B, 0x71, 0x00]),
        (0x57CEB0, [0x8B, 0x86, 0x24, 0x02, 0x00, 0x00]),
        (0x57CFEE, [0x89, 0xAE, 0x24, 0x02, 0x00, 0x00]),
        (0x59F85A, [0x3D, 0x81, 0x02, 0x00, 0x00]),
        (0x5BBD10, [0x56, 0x8B, 0x74, 0x24, 0x08]),
        (0x7101E0, "Ver.060110.00"u8.ToArray()),
    ];

    public static readonly (uint Va, string Url)[] WebLinks =
    [
        (0x715824, "http://www.yugioh-online.net/"),
        (0x7161AC, "http://download.yugioh-online.net/duellogs/last"),
        (0x7192B8, "http://www.yugioh-online.ne.kr/"),
        (0x71A658, "http://www.yugioh-online.ne.kr/top/korean/"),
        (0x71A684, "http://www.yugioh-online.net/top/spanish/"),
        (0x71A6B0, "http://www.yugioh-online.net/top/italian/"),
        (0x71A6DC, "http://www.yugioh-online.net/top/french/"),
        (0x71A708, "http://www.yugioh-online.net/top/german/"),
        (0x71A734, "http://www.yugioh-online.net/top/english/"),
        (0x71A760, "http://www.yugioh-online.net/top/japanese/"),
        (0x71B304, "http://www.yugioh-online.net/man/english/"),
        (0x71B330, "http://www.yugioh-online.ne.kr/man/korean/"),
        (0x71B35C, "http://www.yugioh-online.net/man/spanish/"),
        (0x71B388, "http://www.yugioh-online.net/man/italian/"),
        (0x71B3B4, "http://www.yugioh-online.net/man/french/"),
        (0x71B3E0, "http://www.yugioh-online.net/man/german/"),
        (0x71B40C, "http://www.yugioh-online.net/man/japanese/"),
    ];

    public const uint IndexPageVa = 0x71B1A4;

    public const uint CardCaveVa = 0x6EC7A0;
    public const int CardCaveLength = 0x7C0;
    public static int CardCaveOffset => TextRaw + (int)(CardCaveVa - 0x400000 - TextRva);
    public const uint ProcHeldVa = 0x6ECF60;
    public const int ProcHeldLength = 98;
    public static int ProcHeldOffset => TextRaw + (int)(ProcHeldVa - 0x400000 - TextRva);

    public const uint ChaosVa = 0xB98000;
    public const int ChaosRaw = Length;
    public const int ChaosLength = 0x4000;

    public static int ChaosOffset(uint va) => ChaosRaw + (int)(va - ChaosVa);

    public static int SiteOffset(uint va)
    {
        (uint, int, int)[] sections = [(LobbyRva, LobbyRaw, LobbySize), (RegionRva, RegionRaw, RegionSize),
                                       (CodeRva, CodeRaw, 0x1000), (LinksRva, LinksRaw, LinksSize),
                                       (BoxesRva, BoxesRaw, BoxesSize), (PointerRva, PointerRaw, PointerSize),
                                       (RecordsRva, RecordsRaw, RecordsSize), (PicksRva, PicksRaw, PicksSize),
                                       (LinesRva, LinesRaw, LinesSize), (SummonRva, SummonRaw, SummonSize),
                                       (PlacesRva, PlacesRaw, PlacesSize), (WindowsRva, WindowsRaw, WindowsSize),
                                       .. ListSections, .. SlotSections];
        foreach (var (rva, raw, size) in sections)
            if (va - 0x400000 >= rva && va - 0x400000 < rva + size)
                return raw + (int)(va - 0x400000 - rva);
        throw new ArgumentOutOfRangeException(nameof(va), $"no test section holds 0x{va:x}");
    }

    public static int ListOffset(uint va)
    {
        foreach (var (rva, raw, size) in ListSections)
            if (va - 0x400000 >= rva && va - 0x400000 < rva + size)
                return raw + (int)(va - 0x400000 - rva);
        throw new ArgumentOutOfRangeException(nameof(va), $"no card list section holds 0x{va:x}");
    }

    public const uint TextVirtualSize = 0x792;

    public const uint UpdaterVa = 0x4149A8;
    public const uint RegistryVa = 0x4A40DB;
    public const uint HostVa = 0x71E064;
    public const uint PortVa = 0x67A9F2;
    public const uint DirectDrawVa = 0x4DB103;
    public const uint ActivationVa = 0x5E2338;
    public const uint StubVa = 0x6ECFD0;
    public const uint GunslingerLookVa = 0x416F25;

    public static readonly byte[] GameMasterTest =
    [
        0x8B, 0x91, 0x10, 0x05, 0x00, 0x00, 0x85, 0xD2, 0x75, 0x0A,
        0x8B, 0x91, 0x14, 0x05, 0x00, 0x00, 0x85, 0xD2, 0x74, 0x05,
        0xB8, 0x01, 0x00, 0x00, 0x00, 0x8B, 0x8E, 0xE4, 0x0F, 0x00, 0x00,
    ];

    public static int UpdaterOffset => UpdaterRaw + (int)(UpdaterVa - 0x400000 - UpdaterRva);
    public static int RegistryOffset => RegistryRaw + (int)(RegistryVa - 0x400000 - RegistryRva);
    public static int HostOffset => DataRaw + (int)(HostVa - 0x400000 - DataRva);
    public static int PortOffset => CodeRaw + (int)(PortVa - 0x400000 - CodeRva);
    public static int DirectDrawOffset => DirectDrawRaw + (int)(DirectDrawVa - 0x400000 - DirectDrawRva);
    public static int ActivationOffset => ActivationRaw + (int)(ActivationVa - 0x400000 - ActivationRva);
    public static int GunslingerLookOffset => UpdaterRaw + (int)(GunslingerLookVa - 0x400000 - UpdaterRva);
    public static int StubOffset => TextRaw + (int)(StubVa - 0x400000 - TextRva);
    public static int ChecksumOffset => PeOffset + 24 + 64;
    public static int OptionalHeader => PeOffset + 24;

    // The section table follows the optional header.
    public static int SectionTable => PeOffset + 24 + 0xE0;
    public static int TextVirtualSizeOffset => SectionTable + 6 * 40 + 8;
    public static int DataVirtualSizeOffset => SectionTable + 3 * 40 + 8;

    public static int NextSectionHeader => SectionTable + SectionCount * 40;

    public static byte[] Build(string host = "yugi-gate01.yugioh-online.net", ushort port = 5730)
    {
        var data = new byte[Length];
        data[0] = (byte)'M';
        data[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x3C), PeOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(PeOffset), 0x00004550);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PeOffset + 4), 0x14C);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PeOffset + 6), SectionCount);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PeOffset + 20), 0xE0);
        int optional = OptionalHeader;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(optional), 0x10B);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 4), SizeOfCode);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 28), 0x400000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 32), SectionAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 36), FileAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 56), SizeOfImage);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optional + 60), SizeOfHeaders);
        int table = SectionTable;
        Section(data, table, ".text1", UpdaterRva, UpdaterSize, UpdaterRaw, UpdaterSize);
        Section(data, table + 40, ".text2", RegistryRva, 0x1000, RegistryRaw, 0x1000);
        Section(data, table + 80, ".text3", CodeRva, 0x1000, CodeRaw, 0x1000);
        // Bigger in memory than on disk, like the real .data.
        Section(data, table + 120, ".data", DataRva, DataVirtualSize, DataRaw, 0x1000);
        Section(data, table + 160, ".text4", DirectDrawRva, 0x1000, DirectDrawRaw, 0x1000);
        Section(data, table + 200, ".text5", ActivationRva, 0x1000, ActivationRaw, 0x1000);
        // Smaller in memory than on disk, like the real .text.
        Section(data, table + 240, ".text", TextRva, TextVirtualSize, TextRaw, 0x1000);
        for (int i = 0; i < ListSections.Length; i++)
        {
            var (rva, raw, size) = ListSections[i];
            Section(data, table + 280 + i * 40, $".list{i}", rva, (uint)size, raw, size);
        }
        Section(data, table + 440, ".text6", LobbyRva, LobbySize, LobbyRaw, LobbySize);
        Section(data, table + 480, ".text7", RegionRva, RegionSize, RegionRaw, RegionSize);
        Section(data, table + 520, ".links", LinksRva, LinksSize, LinksRaw, LinksSize);
        Section(data, table + 560, ".boxes", BoxesRva, BoxesSize, BoxesRaw, BoxesSize);
        Section(data, table + 600, ".mouse", PointerRva, PointerSize, PointerRaw, PointerSize);
        Section(data, table + 640, ".duel", RecordsRva, RecordsSize, RecordsRaw, RecordsSize);
        Section(data, table + 680, ".picks", PicksRva, PicksSize, PicksRaw, PicksSize);
        Section(data, table + 720, ".lines", LinesRva, LinesSize, LinesRaw, LinesSize);
        Section(data, table + 760, ".summon", SummonRva, SummonSize, SummonRaw, SummonSize);
        Section(data, table + 800, ".places", PlacesRva, PlacesSize, PlacesRaw, PlacesSize);
        Section(data, table + 840, ".window", WindowsRva, WindowsSize, WindowsRaw, WindowsSize);
        for (int i = 0; i < SlotSections.Length; i++)
        {
            var (rva, raw, size) = SlotSections[i];
            Section(data, table + 880 + i * 40, $".slots{i}", rva, (uint)size, raw, size);
        }
        Section(data, table + 1560, ".rsrc", ResourceRva, ResourceVirtualSize, ResourceRaw, 0x400);

        new byte[] { 0x75, 0x3D }.CopyTo(data, UpdaterOffset);
        new byte[] { 0x68, 0x02, 0x00, 0x00, 0x80 }.CopyTo(data, RegistryOffset);
        GameMasterTest.CopyTo(data, GunslingerLookOffset);
        Encoding.ASCII.GetBytes(host).CopyTo(data, HostOffset);
        Encoding.ASCII.GetBytes("version error.").CopyTo(data, HostOffset + 0x20);
        new byte[] { 0x66, 0xC7, 0x45, 0x14 }.CopyTo(data, PortOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PortOffset + 4), port);
        new byte[] { 0xFF, 0x15, 0xE0, 0xD3, 0x6E, 0x00 }.CopyTo(data, DirectDrawOffset);
        new byte[] { 0x0F, 0x84, 0x90, 0x00, 0x00, 0x00 }.CopyTo(data, ActivationOffset);
        foreach (var (va, bytes) in ListSites)
            bytes.CopyTo(data, ListOffset(va));
        foreach (var (va, bytes) in ChaosSites)
            bytes.CopyTo(data, SiteOffset(va));
        foreach (var site in ClientPatcher.SlotSites)
            site.Original.CopyTo(data, SiteOffset(site.Va));
        foreach (var (va, url) in WebLinks)
            Encoding.ASCII.GetBytes(url).CopyTo(data, SiteOffset(va));
        Encoding.ASCII.GetBytes("index.html").CopyTo(data, SiteOffset(IndexPageVa));
        for (int i = 0; i < 0x200; i++)
            data[CodeRaw + 0x200 + i] = (byte)(i * 37 + 11);
        for (int i = 0; i < (int)TextVirtualSize; i++)
            data[TextRaw + i] = (byte)(i * 53 + 7);
        return data;
    }

    static void Section(byte[] data, int at, string name, uint rva, uint virtualSize, int raw, int rawSize)
    {
        Encoding.ASCII.GetBytes(name).CopyTo(data, at);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 8), virtualSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 12), rva);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 16), (uint)rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 20), (uint)raw);
    }

    public static uint ReferenceChecksum(byte[] data, int checksumOffset)
    {
        ulong sum = 0;
        int remainder = data.Length % 4;
        int count = (data.Length + 3) / 4;
        for (int i = 0; i < count; i++)
        {
            if (i == checksumOffset / 4)
                continue;
            var word = new byte[4];
            Array.Copy(data, i * 4, word, 0, i + 1 == count && remainder != 0 ? remainder : 4);
            sum += BinaryPrimitives.ReadUInt32LittleEndian(word);
            if (sum >= 1UL << 32)
                sum = (sum & 0xFFFFFFFF) + (sum >> 32);
        }
        sum = (sum & 0xFFFF) + (sum >> 16);
        sum += sum >> 16;
        return (uint)(sum & 0xFFFF) + (uint)data.Length;
    }
}
