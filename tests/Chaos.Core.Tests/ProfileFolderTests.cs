using System.Text;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class ProfileFolderTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-profiles-" + Guid.NewGuid().ToString("N"));

    static ProfileFolderTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    static Encoding Ansi(int page) => Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void ProfilesAreUnderCommonDir() =>
        Assert.Equal(Path.Combine(root, "profiles"), ProfileFolder.ProfilesOf(root));

    [Theory]
    [InlineData("5a65726f", 1252, "Zero")]
    [InlineData("5a6feb", 1252, "Zoë")]
    [InlineData("82e482a482ac", 932, "ゆうぎ")]
    [InlineData("5a65726f", 932, "Zero")]
    public void DecodesTheNameThroughTheCodePage(string hex, int page, string name) =>
        Assert.Equal(Path.Combine(root, name), ProfileFolder.CharacterFolder(root, hex, Ansi(page)));

    [Theory]
    [InlineData("5a82", 932)]
    [InlineData("", 1252)]
    [InlineData("zz", 1252)]
    [InlineData("4f6c642e", 1252)]
    [InlineData("612f62", 1252)]
    [InlineData("2e2e", 1252)]
    public void SkipsNamesThatMakeNoFolder(string hex, int page) =>
        Assert.Null(ProfileFolder.CharacterFolder(root, hex, Ansi(page)));

    [Theory]
    [InlineData("deck1", true)]
    [InlineData("DECK~2", true)]
    [InlineData("kaiba~9", true)]
    [InlineData("abcdefgh", true)]
    [InlineData("abcdefghi", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("my deck", false)]
    [InlineData("a\"b", false)]
    [InlineData("a*b", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("a<b", false)]
    [InlineData("a>b", false)]
    [InlineData("a?b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a|b", false)]
    [InlineData("deck.", false)]
    [InlineData("con", false)]
    [InlineData("LPT1.x", false)]
    [InlineData("console", true)]
    [InlineData("déck", false)]
    [InlineData("ゆ", false)]
    public void NamesThatSync(string? name, bool syncs) => Assert.Equal(syncs, ProfileFolder.Syncs(name));

    [Fact]
    public void ListsDeckFilesInAnyCase()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "Deck1.YDC"), []);
        File.WriteAllBytes(Path.Combine(root, "kaiba.ydc"), []);
        File.WriteAllBytes(Path.Combine(root, "kaiba.ydcx"), []);
        File.WriteAllBytes(Path.Combine(root, "config.txt"), []);
        var files = ProfileFolder.DeckFiles(root);
        Assert.Equal(["Deck1", "kaiba"], files.Keys.Order(StringComparer.Ordinal));
        Assert.True(files.ContainsKey("deck1"));
        Assert.Empty(ProfileFolder.DeckFiles(Path.Combine(root, "none")));
    }

    [Fact]
    public void ConfigIsTheNameAndCrLf()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "config.txt"), ProfileFolder.ConfigBytes("deck1"));
        Assert.Equal("deck1\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(root, "config.txt")));
        Assert.Equal("deck1", ProfileFolder.ReadActive(root));
    }

    [Theory]
    [InlineData(new byte[] { 0x64, 0x31, 0x0d, 0x0a }, "d1")]
    [InlineData(new byte[] { 0x64, 0x31 }, "d1")]
    [InlineData(new byte[] { 0x64, 0x31, 0x0d, 0x0a, 0x78, 0x0d, 0x0a }, "d1")]
    [InlineData(new byte[] { 0x64, 0x31, 0x0a }, "d1")]
    [InlineData(new byte[] { 0x64, 0x31, 0x0d }, "d1")]
    [InlineData(new byte[] { 0x64, 0x31, 0x0a, 0x78, 0x0a }, "d1")]
    [InlineData(new byte[] { 0x0a, 0x64, 0x31 }, null)]
    [InlineData(new byte[] { 0x0d, 0x0a }, null)]
    [InlineData(new byte[] { }, null)]
    public void ReadsConfigToTheFirstLineBreak(byte[] bytes, string? name)
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "config.txt"), bytes);
        Assert.Equal(name, ProfileFolder.ReadActive(root));
    }

    [Fact]
    public void ConfigOpenInTheGameIsRead()
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "config.txt");
        File.WriteAllBytes(path, ProfileFolder.ConfigBytes("deck1"));
        using var open = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal("deck1", ProfileFolder.ReadActive(root));
    }

    [Fact]
    public void NoConfigIsNoActive() => Assert.Null(ProfileFolder.ReadActive(root));

    [Fact]
    public void BacksUpTheFolderEachTime()
    {
        string folder = Path.Combine(root, "Zero");
        string backups = Path.Combine(root, "DeckBackups", "100123");
        Assert.Null(ProfileFolder.Backup(folder, backups, DateTimeOffset.UnixEpoch));
        Directory.CreateDirectory(folder);
        Assert.Null(ProfileFolder.Backup(folder, backups, DateTimeOffset.UnixEpoch));
        File.WriteAllBytes(Path.Combine(folder, "deck1.ydc"), YdcFileTests.ClientSave());
        File.WriteAllText(Path.Combine(folder, "config.txt"), "deck1\r\n");
        var start = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        string first = ProfileFolder.Backup(folder, backups, start)!;
        Assert.Equal(YdcFileTests.ClientSave(), File.ReadAllBytes(Path.Combine(first, "deck1.ydc")));
        Assert.Equal("deck1\r\n", File.ReadAllText(Path.Combine(first, "config.txt")));
        string second = ProfileFolder.Backup(folder, backups, start)!;
        Assert.NotEqual(first, second);
        string third = ProfileFolder.Backup(folder, backups, start.AddMinutes(1))!;
        Assert.Equal([first, second, third], Directory.GetDirectories(backups).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RecordRoundTrips()
    {
        var record = new SyncRecord { Names = ["Zero", "Kaiba"], Lines = ["One line."] };
        var zero = record.Start(100123, "Zero");
        zero.ActiveSeen = true;
        zero.BaseActive = "deck1";
        zero.Decks["deck1"] = new DeckRecord { Version = "7.3", Hash = "ab" };
        zero.Refused["bad"] = "cd";
        zero.RefusedActive = "x|deck1";
        record.Save(root);

        var read = SyncRecord.Load(root);
        Assert.Equal(["Zero", "Kaiba"], read.Names);
        Assert.Equal(["One line."], read.Lines);
        var back = read.Of(100123)!;
        Assert.Equal("Zero", back.Folder);
        Assert.True(back.ActiveSeen);
        Assert.Equal("deck1", back.BaseActive);
        Assert.Equal(("7.3", "ab"), (back.Decks["DECK1"].Version, back.Decks["DECK1"].Hash));
        Assert.Equal("cd", back.Refused["BAD"]);
        Assert.Equal("x|deck1", back.RefusedActive);
        Assert.Null(read.Of(5));
        read.Forget(100123);
        Assert.Null(read.Of(100123));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"characters": {"1": null}}""")]
    [InlineData("""{"characters": {"1": {"folder": "a", "decks": {"x": null, "X": {"version": "1.1", "hash": ""}}}}}""")]
    public void DamagedRecordStartsOver(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, SyncRecord.FileName), text);
        var record = SyncRecord.Load(root);
        Assert.True(record.Of(1) is null || record.Of(1)!.Decks.Count <= 1);
        Assert.Equal(new SyncRecord().Characters.Count, SyncRecord.Load(Path.Combine(root, "none")).Characters.Count);
    }
}
