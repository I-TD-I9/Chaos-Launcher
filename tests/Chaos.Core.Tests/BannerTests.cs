using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chaos.Pictures;

namespace Chaos.Tests;

public class BannerTests
{
    const string Hash = "0b97740c27c2d17d158ce7601270c2298809d2a55149baf15a0025ca751da97e";
    const string ListHash = "2222222222222222222222222222222222222222222222222222222222222222";
    const string ListPath = "data/y/online/result/selectpack.txt";

    static string Sha(byte[] file) => Convert.ToHexStringLower(SHA256.HashData(file));

    static (ArtManifest? Manifest, string? Problem) Read(params object[] files) =>
        ArtManifest.Read(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { format = 1, files })), ArtKind.Covers);

    static object Entry(string path, string sha256 = Hash, long size = 1234) => new { path, sha256, size };

    // Six banners that are one picture, and the list.
    static object[] Six(long size = TestBanner.Size, string hash = Hash) =>
        [Entry(ListPath, ListHash, 691), .. TestBanner.Paths.Select(path => Entry(path, hash, size))];

    [Fact]
    public void KnowsItsSixFiles()
    {
        Assert.Equal(TestBanner.Paths, Banner.Paths);
        Assert.Equal(77_816, Banner.Size);
        Assert.All(TestBanner.Paths, path => Assert.True(Banner.IsBanner(path)));
        Assert.False(Banner.IsBanner("data/y/online/result/gift_betatest_k.bmp"));
        Assert.False(Banner.IsBanner("data/y/online/result/p07-1-b31.bmp"));
    }

    [Fact]
    public void AcceptsTheSixAlone()
    {
        var (manifest, problem) = Read(Six());
        Assert.Null(problem);
        Assert.Equal(7, manifest!.Files.Count);
    }

    [Fact]
    public void AcceptsTheSixWithCovers()
    {
        string other = new('1', 64);
        Assert.Null(Read([.. Six(), Entry("data/y/online/result/p07-1-b31.bmp", other, 3000)]).Problem);
    }

    [Fact]
    public void AcceptsSixWithTheirOwnHashes()
    {
        object[] files = [Entry(ListPath, ListHash, 691), .. TestBanner.Paths.Select((path, i) => Entry(path, new string((char)('a' + i), 64), TestBanner.Size))];
        Assert.Null(Read(files).Problem);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void RefusesSomeOfTheSix(int count) =>
        Assert.NotNull(Read([Entry(ListPath, size: 691), .. TestBanner.Paths.Take(count).Select(path => Entry(path, size: TestBanner.Size))]).Problem);

    [Theory]
    [InlineData("data/y/online/result/gift_betatest_k.bmp")]
    [InlineData("data/y/online/result/gift_betatest_E.bmp")]
    [InlineData("data/y/online/result/GIFT_BETATEST_E.bmp")]
    [InlineData("data/y/online/result/gift_betatest_ee.bmp")]
    [InlineData("data/y/online/result/gift_betatest_.bmp")]
    [InlineData("data/y/online/result/gift_betatest_e.txt")]
    [InlineData("data/y/online/result/gift_betatest_e.bmp.new")]
    [InlineData("data/y/online/result/sub/gift_betatest_e.bmp")]
    [InlineData("data/y/online/gift_betatest_e.bmp")]
    [InlineData("data/y/online/result2/gift_betatest_e.bmp")]
    [InlineData("data/card/gift_betatest_e.bmp")]
    [InlineData("gift_betatest_e.bmp")]
    public void RefusesOtherBannerPaths(string path) =>
        Assert.NotNull(Read(Entry(ListPath, size: 691), Entry(path)).Problem);

    [Theory]
    [InlineData(77_815)]
    [InlineData(77_817)]
    [InlineData(0)]
    [InlineData(1_048_576)]
    public void RefusesAnotherSize(long size) => Assert.NotNull(Read(Six(size)).Problem);

    [Fact]
    public void RefusesOneOfAnotherSize()
    {
        object[] files = [Entry(ListPath, ListHash, 691), .. TestBanner.Paths.Select((path, i) => Entry(path, size: i == 3 ? 77_815 : TestBanner.Size))];
        Assert.NotNull(Read(files).Problem);
    }

    [Fact]
    public void RefusesAHashSharedWithACover()
    {
        Assert.NotNull(Read([.. Six(), Entry("data/y/online/result/p07-1-b31.bmp", Hash, 3000)]).Problem);
    }

    [Fact]
    public void CardsTakeNoBanner() =>
        Assert.NotNull(ArtManifest.Read(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            format = 1,
            files = new[] { Entry(TestBanner.Paths[0], size: TestBanner.Size) },
        }))).Problem);

    [Fact]
    public void MadeBannerHasTheHeader()
    {
        Assert.True(Banner.HasHeader(TestBanner.Make()));
        Assert.True(Banner.HasHeader(TestBanner.Make(7)));
    }

    [Fact]
    public void ChecksEachHeaderField()
    {
        Assert.Equal(11, TestBanner.Fields.Length);
        foreach (var (name, at, width, value) in TestBanner.Fields)
        {
            var file = TestBanner.Make();
            TestBanner.Put(file, at, width, value + 1);
            Assert.False(Banner.HasHeader(file), name);
            // A field that is another way wrong, in its last byte.
            file = TestBanner.Make();
            file[at + width - 1] ^= 0x80;
            Assert.False(Banner.HasHeader(file), name + " high");
        }
    }

    [Fact]
    public void RefusesAFlippedHeight()
    {
        // A top-down picture has a negative height.
        var file = TestBanner.Make();
        TestBanner.Put(file, 22, 4, unchecked((uint)-120));
        Assert.False(Banner.HasHeader(file));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(54)]
    [InlineData(77_815)]
    [InlineData(77_817)]
    public void RefusesAnotherLength(int length)
    {
        var made = TestBanner.Make();
        var file = new byte[length];
        Array.Copy(made, file, Math.Min(length, made.Length));
        Assert.False(Banner.HasHeader(file));
    }

    [Fact]
    public void IgnoresThePixels()
    {
        var file = TestBanner.Make();
        file[54] ^= 0xFF;
        file[Banner.Size / 2] ^= 0xFF;
        file[Banner.Size - 3] ^= 0xFF;
        Assert.True(Banner.HasHeader(file));
    }

    [Fact]
    public void HashesDifferWithTheMadePictures() => Assert.NotEqual(Sha(TestBanner.Make(1)), Sha(TestBanner.Make(2)));
}
