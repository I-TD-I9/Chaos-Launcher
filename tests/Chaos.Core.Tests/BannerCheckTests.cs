using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chaos.Pictures;

namespace Chaos.Tests;

public sealed class BannerCheckTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-banner-" + Guid.NewGuid().ToString("N"));
    readonly byte[] banner = TestBanner.Make();

    string Result => Path.Combine(root, "result");

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    static string Sha(byte[] file) => Convert.ToHexStringLower(SHA256.HashData(file));

    // The set as the server lists it, and the six files on disk to match.
    ArtManifest Set(byte[]? listed = null, string[]? paths = null)
    {
        var files = (paths ?? TestBanner.Paths).Select(path => new { path, sha256 = Sha(listed ?? banner), size = (listed ?? banner).Length });
        var list = new { path = ArtManifest.CoverList, sha256 = new string('0', 64), size = 691 };
        var json = JsonSerializer.Serialize(new { format = 1, files = new[] { list }.Concat(files.Select(file => new { file.path, file.sha256, file.size })) });
        return ArtManifest.Read(Encoding.UTF8.GetBytes(json), ArtKind.Covers).Manifest!;
    }

    void Place(byte[]? file = null)
    {
        Directory.CreateDirectory(Result);
        foreach (string path in TestBanner.Paths)
            File.WriteAllBytes(Path.Combine(Result, Path.GetFileName(path)), file ?? banner);
    }

    [Fact]
    public void SixWholeFilesAreInPlace()
    {
        Place();
        Assert.True(BannerCheck.InPlace(Result, Set()));
    }

    [Fact]
    public void FilesOfAnyPictureAreInPlaceWhenTheSetNamesThem()
    {
        var other = TestBanner.Make(9);
        Place(other);
        Assert.True(BannerCheck.InPlace(Result, Set(other)));
        Assert.False(BannerCheck.InPlace(Result, Set(banner)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public void AMissingFileIsNo(int which)
    {
        Place();
        File.Delete(Path.Combine(Result, Path.GetFileName(TestBanner.Paths[which])));
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void AShortFileIsNo(int which)
    {
        Place();
        File.WriteAllBytes(Path.Combine(Result, Path.GetFileName(TestBanner.Paths[which])), banner[..^1]);
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }

    [Fact]
    public void ALongFileIsNo()
    {
        Place();
        File.WriteAllBytes(Path.Combine(Result, Path.GetFileName(TestBanner.Paths[3])), [.. banner, 0]);
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void AnAlteredFileIsNo(int which)
    {
        Place();
        var altered = (byte[])banner.Clone();
        altered[1000] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(Result, Path.GetFileName(TestBanner.Paths[which])), altered);
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }

    [Fact]
    public void NoSetIsNo()
    {
        Place();
        Assert.False(BannerCheck.InPlace(Result, null));
    }

    [Fact]
    public void ASetWithoutTheSixIsNo()
    {
        Place();
        var json = Encoding.UTF8.GetBytes($$"""{"format": 1, "files": [{"path": "{{ArtManifest.CoverList}}", "sha256": "{{new string('0', 64)}}", "size": 691}]}""");
        Assert.False(BannerCheck.InPlace(Result, ArtManifest.Read(json, ArtKind.Covers).Manifest));
    }

    [Fact]
    public void AnUnreadableFolderIsNo()
    {
        Assert.False(BannerCheck.InPlace(Path.Combine(root, "missing"), Set()));
        Assert.False(BannerCheck.InPlace(Path.Combine(root, "bad\0name"), Set()));
        Assert.False(BannerCheck.InPlace("", Set()));
    }

    [Fact]
    public void AFileHeldOpenIsNo()
    {
        Place();
        using var held = new FileStream(Path.Combine(Result, Path.GetFileName(TestBanner.Paths[1])), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }

    [Fact]
    public void AFileInAnotherFolderIsNo()
    {
        Directory.CreateDirectory(Path.Combine(Result, "sub"));
        foreach (string path in TestBanner.Paths)
            File.WriteAllBytes(Path.Combine(Result, "sub", Path.GetFileName(path)), banner);
        Assert.False(BannerCheck.InPlace(Result, Set()));
    }
}
