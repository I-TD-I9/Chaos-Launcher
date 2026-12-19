using System.Text;
using System.Text.Json;
using Chaos.Pictures;

namespace Chaos.Tests;

public class ArtManifestTests
{
    const string Hash = "0b97740c27c2d17d158ce7601270c2298809d2a55149baf15a0025ca751da97e";

    static (ArtManifest? Manifest, string? Problem) Read(string json) => ArtManifest.Read(Encoding.UTF8.GetBytes(json));

    static string Manifest(params object[] files) =>
        JsonSerializer.Serialize(new { format = 1, client = "Ver.060110.00", built = "2026-10-18T12:00:00Z", files });

    static object Entry(string path, string sha256 = Hash, long size = 1234) => new { path, sha256, size };

    [Fact]
    public void ListsFiles()
    {
        var (manifest, problem) = Read(Manifest(Entry("data/card/list_card.txt", size: 117332),
                                                Entry("data/mini/list_card.txt", size: 117332),
                                                Entry("data/card/bc1441.jpg"), Entry("data/mini/bc1441.jpg")));
        Assert.Null(problem);
        Assert.Equal(["data/card/list_card.txt", "data/mini/list_card.txt", "data/card/bc1441.jpg", "data/mini/bc1441.jpg"],
                     manifest!.Files.Select(file => file.Path));
        Assert.Equal(new ArtFile("data/card/list_card.txt", Hash, 117332), manifest.Files[0]);
        Assert.Equal(Hash + ".txt", manifest.Files[0].StoredName);
        Assert.Equal(Hash + ".jpg", manifest.Files[2].StoredName);
    }

    [Fact]
    public void AcceptsMinimalAndEmpty()
    {
        Assert.Single(Read("""{"format": 1, "files": [{"path": "data/card/a.jpg", "sha256": "%", "size": 0}]}""".Replace("%", Hash)).Manifest!.Files);
        Assert.Empty(Read("""{"format": 1, "files": []}""").Manifest!.Files);
    }

    // An HTML page or a truncated list.
    [Theory]
    [InlineData("")]
    [InlineData("<html>Not found</html>")]
    [InlineData("""{"format": 1, "client": "Ver.060110.00", "files": [{"path": "data/card/list_card.txt", "sha256": "00""")]
    [InlineData("""{"ok": false, "error": "not_found"}""")]
    [InlineData("""[{"format": 1, "files": []}]""")]
    [InlineData("""{"format": 2, "files": []}""")]
    [InlineData("""{"format": "1", "files": []}""")]
    [InlineData("""{"format": 1.5, "files": []}""")]
    [InlineData("""{"format": 1}""")]
    [InlineData("""{"format": 1, "files": {}}""")]
    public void RejectsNonManifest(string json)
    {
        var (manifest, problem) = Read(json);
        Assert.Null(manifest);
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("data/card/BC1441.jpg")]
    [InlineData("data/card/bc 1441.jpg")]
    [InlineData("data/card/bc1441.bmp")]
    [InlineData("data/card/bc1441.dll")]
    [InlineData("data/card/bc1441")]
    [InlineData("data/cards/bc1441.jpg")]
    [InlineData("data/card/sub/bc1441.jpg")]
    [InlineData("data/card/../../bc1441.jpg")]
    [InlineData("data/card/..jpg")]
    [InlineData("/data/card/bc1441.jpg")]
    [InlineData("data\\card\\bc1441.jpg")]
    [InlineData("C:/data/card/bc1441.jpg")]
    [InlineData("data/y/duel/card/card.txt")]
    [InlineData("data/card/bc1441.jpg\n")]
    [InlineData("")]
    // Reserved device names, in any folder and extension.
    [InlineData("data/card/con.txt")]
    [InlineData("data/card/prn.jpg")]
    [InlineData("data/mini/aux.txt")]
    [InlineData("data/mini/nul.jpg")]
    [InlineData("data/card/com0.jpg")]
    [InlineData("data/card/com1.jpg")]
    [InlineData("data/mini/com9.txt")]
    [InlineData("data/card/lpt1.txt")]
    [InlineData("data/mini/lpt9.jpg")]
    public void RejectsPathOutsidePictureFolders(string path)
    {
        var (manifest, problem) = Read(Manifest(Entry("data/card/list_card.txt"), Entry(path)));
        Assert.Null(manifest);
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("0B97740C27C2D17D158CE7601270C2298809D2A55149BAF15A0025CA751DA97E")]
    [InlineData("0b97740c27c2d17d158ce7601270c2298809d2a55149baf15a0025ca751da97")]
    [InlineData("0b97740c27c2d17d158ce7601270c2298809d2a55149baf15a0025ca751da97e0")]
    [InlineData("zb97740c27c2d17d158ce7601270c2298809d2a55149baf15a0025ca751da97e")]
    [InlineData("../../../../../../../../../../../../../../../../../../../../../ab")]
    public void RejectsBadHash(string sha256) =>
        Assert.NotNull(Read(Manifest(Entry("data/card/bc1441.jpg", sha256))).Problem);

    [Theory]
    [InlineData("-1")]
    [InlineData("2097153")]
    [InlineData("1.5")]
    [InlineData("\"1234\"")]
    [InlineData("null")]
    public void RejectsBadSize(string size)
    {
        string json = $$"""{"format": 1, "files": [{"path": "data/card/a.jpg", "sha256": "{{Hash}}", "size": {{size}}}]}""";
        Assert.NotNull(Read(json).Problem);
    }

    [Fact]
    public void AcceptsMaxFileSize() =>
        Assert.Null(Read(Manifest(Entry("data/card/a.jpg", size: 2 * 1024 * 1024))).Problem);

    [Fact]
    public void RejectsDuplicatePath()
    {
        Assert.NotNull(Read(Manifest(Entry("data/card/a.jpg"), Entry("data/card/a.jpg"))).Problem);
        // Even with another hash.
        Assert.NotNull(Read(Manifest(Entry("data/card/a.jpg"), Entry("data/card/a.jpg", new string('1', 64)))).Problem);
    }

    [Theory]
    [InlineData("data/card/console.jpg")]
    [InlineData("data/card/com10.jpg")]
    [InlineData("data/mini/nul_1.txt")]
    [InlineData("data/card/auxx.jpg")]
    [InlineData("data/card/xcon.jpg")]
    public void AcceptsDeviceLikeName(string path) =>
        Assert.Null(Read(Manifest(Entry(path))).Problem);

    [Fact]
    public void AllowsSameFileTwice() =>
        Assert.Equal(2, Read(Manifest(Entry("data/card/list_card.txt"), Entry("data/mini/list_card.txt"))).Manifest!.Files.Count);

    [Fact]
    public void RejectsTooManyFilesOrBytes()
    {
        var many = Enumerable.Range(0, 6000).Select(i => Entry($"data/card/bc{i}.jpg", size: 1)).ToArray();
        Assert.Null(Read(Manifest(many)).Problem);
        Assert.NotNull(Read(Manifest([.. many, Entry("data/mini/bc0.jpg", size: 1)])).Problem);

        var heavy = Enumerable.Range(0, 150).Select(i => Entry($"data/card/bc{i}.jpg", size: 2 * 1024 * 1024)).ToArray();
        Assert.Null(Read(Manifest(heavy)).Problem);
        Assert.NotNull(Read(Manifest([.. heavy, Entry("data/mini/bc0.jpg", size: 1)])).Problem);
    }

    [Theory]
    [InlineData("\"Ver.051107.00\"")]
    [InlineData("\"\"")]
    [InlineData("1")]
    public void RejectsOtherClient(string client)
    {
        string json = $$"""{"format": 1, "client": {{client}}, "files": []}""";
        Assert.Null(Read(json).Manifest);
        Assert.NotNull(Read(json).Problem);
    }

    [Theory]
    [InlineData("""[1, 2]""")]
    [InlineData("""[{"path": "data/card/a.jpg", "sha256": "%"}]""")]
    [InlineData("""[{"path": "data/card/a.jpg", "size": 1}]""")]
    [InlineData("""[{"sha256": "%", "size": 1}]""")]
    [InlineData("""[{"path": 7, "sha256": "%", "size": 1}]""")]
    public void RejectsBadEntry(string files) =>
        Assert.NotNull(Read($$"""{"format": 1, "files": {{files.Replace("%", Hash)}}}""").Problem);

    const string Result = "data/y/online/result/";

    static (ArtManifest? Manifest, string? Problem) ReadCovers(string json) =>
        ArtManifest.Read(Encoding.UTF8.GetBytes(json), ArtKind.Covers);

    static object List(long size = 691) => Entry(Result + "selectpack.txt", size: size);

    [Fact]
    public void ListsCovers()
    {
        var (manifest, problem) = ReadCovers(Manifest(List(), Entry(Result + "p07-1-b31.bmp", size: 240056),
                                                      Entry(Result + "inferno-of-the-abyss-art2.bmp", size: 240056)));
        Assert.Null(problem);
        Assert.Equal([Result + "selectpack.txt", Result + "p07-1-b31.bmp", Result + "inferno-of-the-abyss-art2.bmp"],
                     manifest!.Files.Select(file => file.Path));
        Assert.Equal(Hash + ".bmp", manifest.Files[1].StoredName);
        Assert.Equal(Hash + ".txt", manifest.Files[0].StoredName);
    }

    [Theory]
    [InlineData("data/y/online/result/P07-1-B31.bmp")]
    [InlineData("data/y/online/result/p07-1-b31.jpg")]
    [InlineData("data/y/online/result/p07-1-b31.txt")]
    [InlineData("data/y/online/result/p07_1_b31.bmp")]
    [InlineData("data/y/online/result/p07-1-b31")]
    [InlineData("data/y/online/result/p07 1 b31.bmp")]
    [InlineData("data/y/online/result/-p07.bmp")]
    [InlineData("data/y/online/result/p07-.bmp")]
    [InlineData("data/y/online/result/p07--1.bmp")]
    [InlineData("data/y/online/result/..bmp")]
    [InlineData("data/y/online/result/../x.bmp")]
    [InlineData("data/y/online/result/sub/p07-1-b31.bmp")]
    [InlineData("data/y/online/result/Selectpack.txt")]
    [InlineData("data/y/online/result/selectpack.txt.new")]
    [InlineData("data/y/online/other/p07-1-b31.bmp")]
    [InlineData("data/y/online/p07-1-b31.bmp")]
    [InlineData("data/y/online/result2/p07-1-b31.bmp")]
    [InlineData("data/card/p07-1-b31.bmp")]
    [InlineData("/data/y/online/result/p07-1-b31.bmp")]
    [InlineData("data\\y\\online\\result\\p07-1-b31.bmp")]
    [InlineData("C:/data/y/online/result/p07-1-b31.bmp")]
    [InlineData("data/y/online/result/p07-1-b31.bmp\n")]
    [InlineData("")]
    // Reserved device names.
    [InlineData("data/y/online/result/con.bmp")]
    [InlineData("data/y/online/result/prn.bmp")]
    [InlineData("data/y/online/result/aux.bmp")]
    [InlineData("data/y/online/result/nul.bmp")]
    [InlineData("data/y/online/result/com1.bmp")]
    [InlineData("data/y/online/result/lpt9.bmp")]
    public void RejectsCoverPathOutsideRule(string path)
    {
        var (manifest, problem) = ReadCovers(Manifest(List(), Entry(path)));
        Assert.Null(manifest);
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("data/y/online/result/console.bmp")]
    [InlineData("data/y/online/result/com10.bmp")]
    [InlineData("data/y/online/result/con-1.bmp")]
    [InlineData("data/y/online/result/inferno-of-the-abyss-art4.bmp")]
    [InlineData("data/y/online/result/0.bmp")]
    public void AcceptsDeviceLikeCoverName(string path) =>
        Assert.Null(ReadCovers(Manifest(List(), Entry(path))).Problem);

    [Fact]
    public void CoversTakeNoCardPaths() =>
        Assert.NotNull(ReadCovers(Manifest(List(), Entry("data/card/bc1441.jpg"))).Problem);

    [Fact]
    public void CardsTakeNoCoverPaths()
    {
        Assert.NotNull(Read(Manifest(Entry("data/card/list_card.txt"), Entry(Result + "p07-1-b31.bmp"))).Problem);
        Assert.NotNull(Read(Manifest(Entry(Result + "selectpack.txt"))).Problem);
    }

    [Fact]
    public void CoversNeedTheList()
    {
        Assert.NotNull(ReadCovers(Manifest()).Problem);
        Assert.NotNull(ReadCovers(Manifest(Entry(Result + "p07-1-b31.bmp"))).Problem);
    }

    [Fact]
    public void RejectsSecondList()
    {
        Assert.NotNull(ReadCovers(Manifest(List(), List())).Problem);
        Assert.NotNull(ReadCovers(Manifest(List(), Entry(Result + "selectpack.txt", new string('1', 64)))).Problem);
    }

    [Fact]
    public void RejectsCoverTwice()
    {
        Assert.NotNull(ReadCovers(Manifest(List(), Entry(Result + "a.bmp"), Entry(Result + "a.bmp"))).Problem);
        Assert.NotNull(ReadCovers(Manifest(List(), Entry(Result + "a.bmp"), Entry(Result + "a.bmp", new string('1', 64)))).Problem);
    }

    [Fact]
    public void RejectsTooManyCoversOrBytes()
    {
        // 260 files with the list.
        var many = Enumerable.Range(0, 259).Select(i => Entry($"{Result}c{i}.bmp", size: 1)).ToArray();
        Assert.Null(ReadCovers(Manifest([List(), .. many])).Problem);
        Assert.NotNull(ReadCovers(Manifest([List(), .. many, Entry(Result + "more.bmp", size: 1)])).Problem);

        var heavy = Enumerable.Range(0, 63).Select(i => Entry($"{Result}c{i}.bmp", size: 1024 * 1024)).ToArray();
        Assert.Null(ReadCovers(Manifest([List(size: 0), .. heavy, Entry(Result + "last.bmp", size: 1024 * 1024)])).Problem);
        Assert.NotNull(ReadCovers(Manifest([List(size: 1), .. heavy, Entry(Result + "last.bmp", size: 1024 * 1024)])).Problem);
    }

    [Theory]
    [InlineData("1048577")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("null")]
    public void RejectsBadCoverSize(string size)
    {
        string json = $$"""{"format": 1, "files": [{"path": "{{Result}}selectpack.txt", "sha256": "{{Hash}}", "size": {{size}}}]}""";
        Assert.NotNull(ReadCovers(json).Problem);
    }

    [Fact]
    public void AcceptsMaxCoverSize() =>
        Assert.Null(ReadCovers(Manifest(List(), Entry(Result + "a.bmp", size: 1024 * 1024))).Problem);

    [Fact]
    public void CoversTakeOnlyTheirClient()
    {
        Assert.NotNull(ReadCovers("""{"format": 1, "client": "Ver.051107.00", "files": []}""").Problem);
        string json = $$"""{"format": 1, "client": "Ver.060110.00", "covers": 67, "set": "chaos", "files": [{"path": "{{Result}}selectpack.txt", "sha256": "{{Hash}}", "size": 1}]}""";
        Assert.Null(ReadCovers(json).Problem);
    }

    [Theory]
    [InlineData("""{"format": 2, "files": []}""")]
    [InlineData("""{"format": 1}""")]
    [InlineData("<html>Not found</html>")]
    public void RejectsNonCoverManifest(string json) => Assert.Null(ReadCovers(json).Manifest);
}
