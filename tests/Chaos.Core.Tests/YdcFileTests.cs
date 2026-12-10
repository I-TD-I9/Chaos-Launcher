using Chaos.Sync;

namespace Chaos.Tests;

public class YdcFileTests
{
    internal static byte[] ClientSave(byte pad1 = 0, byte pad2 = 0, byte pad3 = 0)
    {
        var file = new List<byte> { 1, pad1, pad2, pad3, 0, 0, 0, 0, 0x28, 0 };
        for (int i = 0; i < 40; i++)
            file.AddRange([(byte)(0x10 + i), 0x02]);
        file.AddRange([1, 0, 0x98, 0x01, 0, 0, 0, 0, 0]);
        return [.. file];
    }

    [Fact]
    public void ReadsTheClientsSave()
    {
        byte[] file = ClientSave();
        Assert.Equal(99, file.Length);
        var deck = YdcFile.Decode(file, out var problem)!;
        Assert.Equal(YdcProblem.None, problem);
        Assert.Equal(40, deck.Main.Length);
        Assert.Equal(0x210, deck.Main[0]);
        Assert.Equal(0x237, deck.Main[39]);
        Assert.Equal([(ushort)0x198], deck.Fusion);
        Assert.Empty(deck.Side);
        Assert.Equal(0, deck.DeckId);
        Assert.Equal(0, deck.Flags);
        Assert.Equal(file, YdcFile.Encode(deck));
    }

    [Fact]
    public void PadBytesAreIgnored()
    {
        byte[] saved = ClientSave(0x40, 0xDD, 0x01);
        var deck = YdcFile.Decode(saved, out _)!;
        Assert.Equal(YdcFile.Decode(ClientSave(), out _)!.Hash, deck.Hash);
        Assert.Equal(ClientSave(), YdcFile.Encode(deck));
    }

    [Fact]
    public void FileOrderIsMainFusionSide()
    {
        var deck = new YdcDeck([0x0001], [0x0002, 0x0003], [0x0004], 0x1234, 0x56);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 2, 0, 2, 0, 3, 0, 1, 0, 4, 0, 0x34, 0x12, 0x56 },
                     YdcFile.Encode(deck));
    }

    [Fact]
    public void TailCountsInTheHash()
    {
        var plain = new YdcDeck([1], [], []);
        Assert.NotEqual(plain.Hash, new YdcDeck([1], [], [], 0, 1).Hash);
        Assert.NotEqual(plain.Hash, new YdcDeck([1], [], [], 1, 0).Hash);
        Assert.NotEqual(plain.Hash, new YdcDeck([], [1], []).Hash);
        Assert.Equal(plain.Hash, new YdcDeck([1], [], []).Hash);
    }

    [Fact]
    public void SmallestAndLargest()
    {
        Assert.Equal(17, YdcFile.Least);
        Assert.Equal(237, YdcFile.Most);
        var empty = new YdcDeck([], [], []);
        Assert.Equal(YdcFile.Least, YdcFile.Encode(empty).Length);
        var full = new YdcDeck(new ushort[80], new ushort[15], new ushort[15]);
        byte[] file = YdcFile.Encode(full);
        Assert.Equal(YdcFile.Most, file.Length);
        Assert.NotNull(YdcFile.Decode(file, out _));
    }

    [Theory]
    [InlineData(81, 0, 0)]
    [InlineData(0, 16, 0)]
    [InlineData(0, 0, 16)]
    public void MoreThanTheGameHoldsIsTooBig(int main, int fusion, int side)
    {
        var deck = new YdcDeck(new ushort[main], new ushort[fusion], new ushort[side]);
        Assert.Throws<ArgumentException>(() => YdcFile.Encode(deck));
        var file = new List<byte> { 1, 0, 0, 0, 0, 0, 0, 0 };
        foreach (int count in new[] { main, fusion, side })
        {
            file.AddRange([(byte)count, 0]);
            file.AddRange(new byte[2 * count]);
        }
        file.AddRange([0, 0, 0]);
        Assert.Null(YdcFile.Decode(file.ToArray(), out var problem));
        Assert.Equal(YdcProblem.TooBig, problem);
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 1, 0, 0, 0, 0x3c, 0xe2, 0xc3, 0x3f, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    public void RefusedHeaders(byte[] file)
    {
        Assert.Null(YdcFile.Decode(file, out var problem));
        Assert.Equal(YdcProblem.Header, problem);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0 })]
    public void DamagedFiles(byte[] file)
    {
        Assert.Null(YdcFile.Decode(file, out var problem));
        Assert.Equal(YdcProblem.Malformed, problem);
        Assert.Null(YdcFile.HashOf(file));
    }
}
