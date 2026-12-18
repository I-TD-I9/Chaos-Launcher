using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    Task<SyncReport> RunAsync(string saves, bool play = true) => Sync().RunAsync(saves, default, play);

    [Fact]
    public async Task AFolderMadeAgainByTheGameAfterAnOutageIsAFirstSync()
    {
        await RunAsync();
        Directory.Delete(Saves, recursive: true);
        server.Answer = (System.Net.HttpStatusCode.ServiceUnavailable, """{"ok": false, "error": "busy"}""");
        Assert.Equal(SyncOutcome.Busy, (await RunAsync()).Outcome);
        server.Answer = null;
        Assert.Empty(Record.Decks);
        GameSaves("deck1", 5);
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Contains(zero.Decks, stored => HashOf(stored) == game);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public async Task DeckFilesRemovedAndOneSavedAgainInAFolderMadeAgainAreAFirstSync()
    {
        await RunAsync();
        Directory.Delete(Folder, recursive: true);
        GameSaves("deck1", 5);
        MadeAgain();
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Contains(zero.Decks, stored => HashOf(stored) == game);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public async Task OneDeckEditedAndTheOtherDeletedIsAnOrdinaryPass()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        GameSaves("deck1", 41);
        await RunAsync();
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
        Assert.Null(zero.Find("kaiba"));
        Assert.Single(Directory.GetDirectories(Backups));
        Assert.False(File.Exists(DeckFile("deck1~2")));
    }

    void MadeAgain(TimeSpan? later = null)
    {
        Directory.SetCreationTimeUtc(Folder, Directory.GetCreationTimeUtc(Folder) + (later ?? TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public async Task ARemadeFolderWithOnlyOneRecordedDeckIsAFirstSync()
    {
        zero.Decks.Remove(zero.Find("kaiba")!);
        await RunAsync();
        Assert.Single(Record.Decks);
        Directory.Delete(Saves, recursive: true);
        GameSaves("deck1", 5);
        MadeAgain();
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Contains(zero.Decks, stored => HashOf(stored) == game);
    }

    [Fact]
    public async Task ARemadeFolderIsAFirstSyncThatKeepsBothVersions()
    {
        zero.Decks.Remove(zero.Find("kaiba")!);
        await RunAsync();
        Directory.Delete(Saves, recursive: true);
        GameSaves("deck1", 5);
        MadeAgain(TimeSpan.FromHours(3));
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Equal(game, HashOf(zero.Find("deck1~2")!));
        Assert.Equal(zero.Find("deck1~2")!.Version, Record.Decks["deck1~2"].Version);
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }

    [Fact]
    public async Task ABoundFolderStoresItsCreationTime()
    {
        await RunAsync();
        Assert.Equal(new DateTimeOffset(Directory.GetCreationTimeUtc(Folder), TimeSpan.Zero), Record.Created);
    }

    [Fact]
    public async Task ACreationTimeAnHourOffFromDaylightSavingIsTheSameFolder()
    {
        await RunAsync();
        Directory.SetCreationTimeUtc(Folder, Directory.GetCreationTimeUtc(Folder).AddHours(1).AddSeconds(1));
        File.Delete(DeckFile("kaiba"));
        GameSaves("deck1", 41);
        await RunAsync();
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
    }

    [Fact]
    public async Task AFolderMadeAgainAfterAWipeIsStampedAndTheNextSessionIsNotAFirstSync()
    {
        await RunAsync();
        Directory.Delete(Folder, recursive: true);
        var record = SyncRecord.Load(Launcher);
        record.Of(100123)!.Created = record.Of(100123)!.Created!.Value.AddHours(-3);
        record.Save(Launcher);
        await RunAsync();
        Assert.Equal(new DateTimeOffset(Directory.GetCreationTimeUtc(Folder), TimeSpan.Zero), Record.Created);
        GameSaves("deck1", 41);
        await RunAsync();
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
        Assert.Null(zero.Find("deck1~2"));
    }

    [Fact]
    public async Task ARecordWithoutACreationTimeKeepsTheOldCheckUntilItIsBoundAgain()
    {
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        record.Of(100123)!.Created = null;
        record.Save(Launcher);
        File.Delete(DeckFile("kaiba"));
        GameSaves("deck1", 41);
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.NotNull(Record.Created);
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Equal(game, HashOf(zero.Find("deck1~2")!));
    }

    [Fact]
    public async Task AFolderCopiedInWithANewCreationTimeIsAFirstSync()
    {
        await RunAsync();
        GameSaves("deck1", 7);
        MadeAgain();
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Equal(game, HashOf(zero.Find("deck1~2")!));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(3603)]
    [InlineData(-3603)]
    public async Task ACreationTimeOutsideTheSlackIsAFirstSync(int seconds)
    {
        await RunAsync();
        GameSaves("deck1", 7);
        MadeAgain(TimeSpan.FromSeconds(seconds));
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.Equal(40, zero.Find("deck1")!.Main.Length);
        Assert.Equal(game, HashOf(zero.Find("deck1~2")!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3600)]
    public async Task ACreationTimeInsideTheSlackIsTheSameFolder(int seconds)
    {
        await RunAsync();
        MadeAgain(TimeSpan.FromSeconds(seconds));
        File.Delete(DeckFile("kaiba"));
        GameSaves("deck1", 41);
        await RunAsync();
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
    }

    [Fact]
    public async Task AMovedSaveFolderRebindsEachCharacterOnItsOwn()
    {
        server.Add(100124, "Bad").FolderOk = false;
        await RunAsync();
        string other = Path.Combine(root, "other");
        ServerHas("web", 40);
        await RunAsync(other);
        Assert.Equal(Path.GetFullPath(Saves), SyncRecord.Load(Launcher).Root);
        Assert.Equal(Path.GetFullPath(other), Record.Root);
        string edited = Path.Combine(other, "profiles", "Zero", "deck1.ydc");
        File.WriteAllBytes(edited, YdcFile.Encode(new YdcDeck([.. Enumerable.Range(0x500, 41).Select(n => (ushort)n)], [], [])));
        await RunAsync(other);
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
        await RunAsync();
        Assert.NotNull(zero.Find("web"));
        Assert.True(File.Exists(DeckFile("web")));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }
}
