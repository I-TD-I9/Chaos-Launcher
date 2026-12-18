using System.Text;

using Chaos.Sync;

namespace Chaos.Tests;

public sealed class PathGuardTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-pathguard-" + Guid.NewGuid().ToString("N"));

    static PathGuardTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    static Encoding Ansi(int page) => Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    static string Hex(string name, int page = 1252) => Convert.ToHexStringLower(Ansi(page).GetBytes(name));

    public void Dispose()
    {
        foreach (string link in Directory.Exists(root) ? Directory.GetDirectories(root, "link*") : [])
            Directory.Delete(link);
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    static bool MakeLink(string link, string target, string kind) => Junction.Make(link, target, kind);

    [Theory]
    [InlineData("CON", true)]
    [InlineData("nul", true)]
    [InlineData("Com1", true)]
    [InlineData("lpt9", true)]
    [InlineData("com0", true)]
    [InlineData("con.txt", true)]
    [InlineData("AUX.ydc", true)]
    [InlineData("COM¹", true)]
    [InlineData("COM²", true)]
    [InlineData("LPT³", true)]
    [InlineData("prn", true)]
    [InlineData("console", false)]
    [InlineData("com10", false)]
    [InlineData("Zero", false)]
    public void DeviceNamesRefused(string name, bool device) => Assert.Equal(device, PathGuard.IsDevice(name));

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("Com1")]
    [InlineData("con.x")]
    public void DeviceFoldersRefused(string name) =>
        Assert.Equal(PathRefusal.DeviceName, PathGuard.Folder(root, Hex(name), Ansi(1252)).Refusal);

    [Theory]
    [InlineData("..\\x")]
    [InlineData("a/b")]
    [InlineData("C:x")]
    [InlineData("x:s")]
    [InlineData("\\\\?\\x")]
    [InlineData("..")]
    [InlineData("a b")]
    [InlineData("toolongname")]
    public void TraversalNamesRefused(string name)
    {
        Assert.False(PathGuard.DeckFile(root, name).Ok);
        Assert.Equal(PathRefusal.FileName, PathGuard.DeckFile(root, name).Refusal);
    }

    [Theory]
    [InlineData("..\\x")]
    [InlineData("a/b")]
    [InlineData("C:x")]
    [InlineData("x:s")]
    [InlineData("\\\\?\\x")]
    [InlineData("..")]
    public void TraversalFoldersRefused(string name) =>
        Assert.Equal(PathRefusal.FolderName, PathGuard.Folder(root, Hex(name), Ansi(1252)).Refusal);

    [Theory]
    [InlineData("Zero.")]
    [InlineData("Zero ")]
    [InlineData(" Zero")]
    [InlineData(".")]
    public void TrailingDotAndSpaceRefused(string name) =>
        Assert.Equal(PathRefusal.FolderName, PathGuard.Folder(root, Hex(name), Ansi(1252)).Refusal);

    [Theory]
    [InlineData("ZERO~1")]
    [InlineData("~")]
    [InlineData("a~b")]
    public void TildeInFolderRefused(string name) =>
        Assert.Equal(PathRefusal.FolderName, PathGuard.Folder(root, Hex(name), Ansi(1252)).Refusal);

    [Theory]
    [InlineData("", PathRefusal.NotHex)]
    [InlineData("zz", PathRefusal.NotHex)]
    [InlineData("abc", PathRefusal.NotHex)]
    [InlineData("5a82", PathRefusal.NotAnsi)]
    public void BadHexRefused(string hex, PathRefusal refusal) => Assert.Equal(refusal, PathGuard.Folder(root, hex, Ansi(932)).Refusal);

    [Fact]
    public void CaseFoldTwinsBothRefused()
    {
        var twins = PathGuard.Twins(["Zero", "ZERO", "Kaiba", "zero"]);
        Assert.Contains("ZERO", twins);
        Assert.Contains("zero", twins);
        Assert.DoesNotContain("Kaiba", twins);
        Assert.Empty(PathGuard.Twins(["a", "b"]));
    }

    [Fact]
    public void SymlinkAndJunctionRefused()
    {
        Directory.CreateDirectory(root);
        string target = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(target);
        string junction = Path.Combine(root, "link-j");
        Assert.True(MakeLink(junction, target, "/J"));
        Assert.True(PathGuard.IsLink(junction));
        Assert.False(PathGuard.IsLink(target));
        Assert.Equal(PathRefusal.Link, PathGuard.Folder(junction, Hex("Zero"), Ansi(1252)).Refusal);
        Directory.CreateDirectory(Path.Combine(root, "profiles"));
        Assert.True(MakeLink(Path.Combine(root, "profiles", "Zero"), target, "/J"));
        Assert.Equal(PathRefusal.Link, PathGuard.Folder(Path.Combine(root, "profiles"), Hex("Zero"), Ansi(1252)).Refusal);
        Assert.Equal(PathRefusal.Link, PathGuard.DeckFile(Path.Combine(root, "profiles", "Zero"), "deck1").Refusal);
        Assert.Equal(PathRefusal.None, PathGuard.Folder(Path.Combine(root, "profiles"), Hex("Kaiba"), Ansi(1252)).Refusal);
        Directory.Delete(Path.Combine(root, "profiles", "Zero"));
        Directory.Delete(junction);
        string symlink = Path.Combine(root, "link-s");
        if (MakeLink(symlink, target, "/D"))
        {
            Assert.True(PathGuard.IsLink(symlink));
            Assert.Equal(PathRefusal.Link, PathGuard.Folder(symlink, Hex("Zero"), Ansi(1252)).Refusal);
            Directory.Delete(symlink);
        }
    }

    [Fact]
    public void FolderThatIsAFileRefused()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Zero"), "x");
        Assert.Equal(PathRefusal.Link, PathGuard.Folder(root, Hex("Zero"), Ansi(1252)).Refusal);
    }

    [Fact]
    public void DeckFileThatIsAFolderRefused()
    {
        Directory.CreateDirectory(Path.Combine(root, "deck1.ydc"));
        Assert.Equal(PathRefusal.Link, PathGuard.DeckFile(root, "deck1").Refusal);
    }

    [Fact]
    public void LongPathRefused()
    {
        string profiles = Path.Combine(Path.GetTempPath(), new string('a', 200));
        Assert.Equal(PathRefusal.None, PathGuard.Folder(Path.Combine(Path.GetTempPath(), "short"), Hex("Zero"), Ansi(1252)).Refusal);
        Assert.Equal(PathRefusal.TooLong, PathGuard.Folder(profiles, Hex("Zero"), Ansi(1252)).Refusal);
        string edge = Path.GetTempPath() + new string('b', PathGuard.PathMost - 16 - 1 - 4 - 1 - Path.GetTempPath().Length);
        Assert.Equal(PathRefusal.None, PathGuard.Folder(edge, Hex("Zero"), Ansi(1252)).Refusal);
        Assert.Equal(PathRefusal.TooLong, PathGuard.Folder(edge + "c", Hex("Zero"), Ansi(1252)).Refusal);

    }

    [Fact]
    public void ShortNameAliasRefused()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "kaibalong.ydc"), []);
        static string? Alias(string path) =>
            Path.GetFileName(path) == "kaibalong.ydc" ? Path.Combine(Path.GetDirectoryName(path)!, "KAIBAX~9.YDC") : path;
        Assert.Equal(PathRefusal.ShortNameAlias, PathGuard.DeckFile(root, "kaibax~9", Alias).Refusal);
        Assert.Equal(PathRefusal.ShortNameAlias, PathGuard.DeckFile(root, "KAIBAX~9", Alias).Refusal);
        Assert.True(PathGuard.DeckFile(root, "kaibax~2", Alias).Ok);
        Assert.True(PathGuard.DeckFile(root, "kaibax", Alias).Ok);
        Assert.True(PathGuard.DeckFile(root, "kaibax~9", path => path).Ok);
        File.WriteAllBytes(Path.Combine(root, "kaibax~9.ydc"), []);
        Assert.True(PathGuard.DeckFile(root, "kaibax~9", path => path).Ok);

    }

    [Fact]
    public void ConfigAllowedAndNothingElse()
    {
        Directory.CreateDirectory(root);
        Assert.Equal(Path.Combine(root, "config.txt"), PathGuard.ConfigFile(root).Path);
        foreach (string other in new[] { "config.txt", "login.txt", "system.dat", "yugi_usr.dat", "duellogs\\x" })
            Assert.False(PathGuard.DeckFile(root, other).Ok);
        Assert.Equal(Path.Combine(root, "deck1.ydc"), PathGuard.DeckFile(root, "deck1").Path);
        Assert.Equal(Path.Combine(root, "kaiba~2.ydc"), PathGuard.DeckFile(root, "kaiba~2").Path);
    }

    [Fact]
    public void FolderNamesTheCharacterUnderProfiles()
    {
        var folder = PathGuard.Folder(root, Hex("Zero"), Ansi(1252));
        Assert.True(folder.Ok);
        Assert.Equal(Path.Combine(root, "Zero"), folder.Path);
        Assert.Equal(PathRefusal.None, folder.Refusal);
    }
}
