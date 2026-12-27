using System.Buffers.Binary;
using Chaos.Client;

namespace Chaos.Tests;

public class JoystickPatchTests
{
    static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

    // From the listing.
    static readonly byte[] StubBytes = Hex(
        "80 3D A8 30 B9 00 00 74 06 89 AE 24 02 00 00 8B 86 24 02 00 00 C3 "
        + "83 BE 24 02 00 00 02 75 07 C6 05 A8 30 B9 00 01 89 AE 24 02 00 00 C3");

    const uint Stub = 0xB99280;

    // Address, original bytes, patched bytes, where it goes.
    static readonly (uint Va, byte[] Original, byte[] Patched, uint Target)[] Sites =
    [
        (0x57CEB0, Hex("8B 86 24 02 00 00"), Hex("E8 CB C3 61 00 90"), 0xB99280),
        (0x57CFEE, Hex("89 AE 24 02 00 00"), Hex("E8 A3 C2 61 00 90"), 0xB99296),
    ];

    static byte[] PatchedImage() => ClientPatcher.Patch(TestImage.Build(), ServerEndpoints.Public);

    [Fact]
    public void StubMatchesListing()
    {
        Assert.Equal(Convert.ToHexStringLower(StubBytes), Convert.ToHexStringLower(ClientPatcher.JoystickStub));
        Assert.Equal(Stub, ClientPatcher.JoystickVa);
        // Inside .chaos, between the effect window and the card slots.
        Assert.True(ClientPatcher.EffectsVa + (uint)ClientPatcher.EffectsStub.Length <= Stub);
        Assert.True(Stub + (uint)StubBytes.Length <= ClientPatcher.SlotsVa);
        // Each part does what the instruction it stands for did.
        Assert.Equal(Sites[0].Original, StubBytes[15..21]);
        Assert.Equal(Sites[1].Original, StubBytes[38..44]);
    }

    [Fact]
    public void BranchesSkipOneInstruction()
    {
        Assert.Equal((0x74, 6), (StubBytes[7], StubBytes[8]));
        Assert.Equal(Hex("89 AE 24 02 00 00"), StubBytes[9..15]);
        Assert.Equal((0x75, 7), (StubBytes[29], StubBytes[30]));
        Assert.Equal(Hex("C6 05 A8 30 B9 00 01"), StubBytes[31..38]);
    }

    [Fact]
    public void AnswerIsKeptInOwnData()
    {
        Assert.Equal(ClientPatcher.NoJoystickVa, BinaryPrimitives.ReadUInt32LittleEndian(StubBytes.AsSpan(2)));
        Assert.Equal(ClientPatcher.NoJoystickVa, BinaryPrimitives.ReadUInt32LittleEndian(StubBytes.AsSpan(33)));
        Assert.InRange(ClientPatcher.NoJoystickVa, ClientPatcher.TitlesStateVa, ClientPatcher.OffersStateVa - 1);
        // Nothing else uses it.
        var contents = ClientPatcher.ChaosContents();
        var address = BitConverter.GetBytes(ClientPatcher.NoJoystickVa);
        int found = Enumerable.Range(0, contents.Length - 3).Count(i => contents.AsSpan(i, 4).SequenceEqual(address));
        Assert.Equal(2, found);
    }

    [Fact]
    public void SitesGoWhereTheyShould()
    {
        Assert.Equal(Sites.Length, ClientPatcher.JoystickSites.Length);
        foreach (var ((va, original, bytes, target), site) in Sites.Zip(ClientPatcher.JoystickSites))
        {
            Assert.Equal(va, site.Va);
            Assert.Equal(original, site.Original);
            Assert.Equal(bytes, site.Patched);
            Assert.Equal((0xE8, 0x90), (bytes[0], bytes[5]));
            Assert.Equal(target, (uint)(va + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))));
        }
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
        foreach (var (va, original, _, _) in Sites)
        {
            var image = TestImage.Build();
            image[TestImage.SiteOffset(va) + original.Length - 1] ^= 0x01;
            Assert.Throws<PatchException>(() => ClientPatcher.Patch(image, ServerEndpoints.Public));
        }
    }

    [Fact]
    public void NoSiteWithoutStub()
    {
        Assert.Throws<PatchException>(() => ClientPatcher.LookForJoystickOnce(new PeImage(TestImage.Build())));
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
        // The game marks a missing joystick with 13h, which both parts write.
        Assert.Equal(Hex("BD 13 00 00 00 57"), retail.Read(0x57CEAA, 6).ToArray());
    }
}
