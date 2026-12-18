using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    static readonly TimeSpan Later = TimeSpan.FromMinutes(5);

    FakeSyncServer.Character Second() =>
        server.Add(100200, "Kaiba", FakeSyncServer.Make("blue", 40, 0xD00), FakeSyncServer.Make("white", 40, 0xE00));

    string SecondFolder => Path.Combine(Saves, "profiles", "Kaiba");

    void Account(params FakeSyncServer.Character[] who)
    {
        server.Characters.Clear();
        server.Characters.AddRange(who);
        clock.Advance(Later);
    }

    [Fact]
    public async Task TheRecordOfACharacterThatIsNotListedStays()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        var record = SyncRecord.Load(Launcher);
        Assert.Equal(2, record.Characters.Count);
        Assert.Equal(2, record.Of(100123)!.Decks.Count);
        Assert.True(File.Exists(Path.Combine(SecondFolder, "blue.ydc")));
    }

    [Fact]
    public async Task ThenBThenAComesBackWithoutACopy()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        ServerSaves("kaiba", 45);
        Account(zero);
        await sync.RunAsync(Saves);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba~2")));
        Assert.Null(zero.Find("kaiba~2"));
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task OnlyListedCharactersAreReadWrittenOrDeletedFrom()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        byte[] kept = File.ReadAllBytes(DeckFile("deck1"));
        GameSaves("kaiba", 42);
        File.Delete(DeckFile("deck1"));
        ServerSaves("kaiba", 45);
        Account(other);
        await sync.RunAsync(Saves);
        Assert.Empty(server.Pushes);
        Assert.False(File.Exists(DeckFile("deck1")));
        Assert.Equal(42, YdcFile.Decode(File.ReadAllBytes(DeckFile("kaiba")), out _)!.Main.Length);
        Assert.NotNull(zero.Find("deck1"));
        Assert.Equal(kept, zero.Find("deck1")!.File);
    }

    async Task<DeckSync> AwayThenBackAsync()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        Account(zero);
        return sync;
    }

    [Fact]
    public async Task ADeckTheGameDeletesAfterAnotherPlayerWasOnIsDeletedOnTheServer()
    {
        var sync = await AwayThenBackAsync();
        sync.GameStarted(Saves);
        File.Delete(DeckFile("kaiba"));
        await sync.RunAsync(Saves, default, play: false);
        Assert.Null(zero.Find("kaiba"));
        Assert.Contains(zero.Trash, born => born > 0);
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ADeckClearedAwayWhileAnotherPlayerHadTheLauncherComesBack()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        File.Delete(DeckFile("kaiba"));
        Account(zero);
        sync.GameStarted(Saves);
        await sync.RunAsync(Saves, default, play: false);
        Assert.NotNull(zero.Find("kaiba"));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }

    [Fact]
    public async Task WithTheLauncherRestartedTheDeckComesBack()
    {
        (await AwayThenBackAsync()).GameStarted(Saves);
        var sync = Sync();
        File.Delete(DeckFile("kaiba"));
        await sync.RunAsync(Saves, default, play: false);
        Assert.NotNull(zero.Find("kaiba"));
        Assert.True(File.Exists(DeckFile("kaiba")));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }

    [Fact]
    public async Task ACharacterThatWasListedLastPassMayDeleteWithoutAGameStart()
    {
        await RunAsync();
        clock.Advance(Later);
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
    }

    [Fact]
    public async Task AtMostFortyCharactersAreKeptAndTheOldestUnlistedGoFirst()
    {
        var old = new SyncRecord { Passed = clock.GetUtcNow() };
        for (int n = 0; n < 45; n++)
            old.Start(500 + n, "F" + n).Seen = clock.GetUtcNow() - TimeSpan.FromMinutes(n + 1);
        old.Save(Launcher);
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Equal(SyncRecord.CharactersMost, record.Characters.Count);
        Assert.NotNull(record.Of(100123));
        Assert.NotNull(record.Of(500));
        Assert.NotNull(record.Of(538));
        Assert.Null(record.Of(539));
        Assert.Null(record.Of(544));
    }

    [Fact]
    public async Task AListedCharacterTakingTheFolderOfAnUnlistedRecordEndsThatRecord()
    {
        var old = new SyncRecord { Passed = clock.GetUtcNow() };
        old.Start(555, "Zero").Seen = clock.GetUtcNow() - Later;
        old.Save(Launcher);
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Null(record.Of(555));
        Assert.Equal("Zero", record.Of(100123)!.Folder);
    }

    [Fact]
    public async Task ARenameIgnoresUnlistedRecordsOnTheOldFolder()
    {
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        record.Start(555, "Zero").Seen = clock.GetUtcNow() - Later;
        record.Save(Launcher);
        zero.NameHex = Hex("Zed");
        await RunAsync();
        Assert.False(Directory.Exists(Profile("Zero")));
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.Equal("Zed", Record.Folder);
    }

    [Fact]
    public async Task ANumberThatComesBackWithAnotherNameMovesNoFolder()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        var other = Second();
        Account(other);
        await sync.RunAsync(Saves);
        zero.NameHex = Hex("Neo");
        Account(zero);
        await sync.RunAsync(Saves);
        Assert.True(File.Exists(DeckFile("deck1")));
        Assert.True(File.Exists(Path.Combine(Profile("Neo"), "deck1.ydc")));
        Assert.Equal("Neo", Record.Folder);
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }

    [Fact]
    public async Task ARenameOfACharacterListedLastPassMovesItsFolder()
    {
        var sync = Sync();
        await sync.RunAsync(Saves);
        clock.Advance(Later);
        zero.NameHex = Hex("Zed");
        await sync.RunAsync(Saves);
        Assert.False(Directory.Exists(Profile("Zero")));
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
    }

    [Fact]
    public async Task APassRecordsWhenItListedACharacter()
    {
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Equal(clock.GetUtcNow(), record.Passed);
        Assert.Equal(clock.GetUtcNow(), record.Of(100123)!.Seen);
    }
}
