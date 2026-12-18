using System.Net;
using System.Text.Json.Nodes;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests : IDisposable
{
    static readonly Uri Api = ServerEndpoints.Public.Api;
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-decksync-" + Guid.NewGuid().ToString("N"));
    readonly FakeSyncServer server = new();
    readonly ManualClock clock = new();
    readonly FakeSyncServer.Character zero;

    public DeckSyncTests()
    {
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        zero = server.Add(100123, "Zero", FakeSyncServer.Make("deck1", 40), FakeSyncServer.Make("kaiba", 20, 0x300));
        zero.Active = "deck1";
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    string Launcher => Path.Combine(root, "launcher");
    string Saves => Path.Combine(root, "saves");
    string Folder => Path.Combine(Saves, "profiles", "Zero");
    string DeckFile(string name) => Path.Combine(Folder, name + ".ydc");
    string Config => Path.Combine(Folder, "config.txt");

    DeckSync Sync(Func<bool>? gameRunning = null) => new(new SyncApi(new HttpClient(server), Api, clock), Launcher, clock, gameRunning);

    Task<SyncReport> RunAsync() => Sync().RunAsync(Saves);

    string Backups => Path.Combine(Launcher, DeckSync.BackupsFolder, "100123");

    CharacterRecord Record => SyncRecord.Load(Launcher).Of(100123)!;

    void GameSaves(string name, int main, ushort first = 0x500)
    {
        Directory.CreateDirectory(Folder);
        byte[] file = YdcFile.Encode(new YdcDeck([.. Enumerable.Range(first, main).Select(n => (ushort)n)], [], []));
        file[1] = 0x40;
        file[2] = 0xDD;
        File.WriteAllBytes(DeckFile(name), file);
    }

    void ServerSaves(string name, int main, ushort first = 0x700)
    {
        var deck = zero.Find(name)!;
        deck.Main = [.. Enumerable.Range(first, main).Select(n => (ushort)n)];
        deck.Rev++;
        deck.Starter = false;
    }

    static string? HashOf(string path) => YdcFile.HashOf(File.ReadAllBytes(path));

    static string HashOf(FakeSyncServer.Deck deck) => YdcFile.HashOf(deck.File)!;

    List<JsonObject> Changes() => [.. server.Pushes.SelectMany(push => push["changes"]!.AsArray()).Select(c => c!.AsObject())];

    [Fact]
    public async Task NothingWithoutALink()
    {
        LinkToken.Forget(Launcher);
        Assert.Equal(SyncOutcome.NotLinked, (await RunAsync()).Outcome);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task NoSaveFolderIsNoSync()
    {
        Assert.Equal(SyncOutcome.NoFolder, (await Sync().RunAsync(null)).Outcome);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task NewPcGetsEveryDeckAndTheActiveOne()
    {
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(zero.Find("deck1")!.File, File.ReadAllBytes(DeckFile("deck1")));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal("deck1\r\n"u8.ToArray(), File.ReadAllBytes(Config));
        Assert.Equal(3, report.Written);
        Assert.Empty(server.Pushes);
        var record = Record;
        Assert.Equal("Zero", record.Folder);
        Assert.Equal(zero.Find("deck1")!.Version, record.Decks["deck1"].Version);
        Assert.Equal("deck1", record.BaseActive);
        Assert.Equal("Den PC", SyncRecord.Load(Launcher).Label);
    }

    [Fact]
    public async Task UnplayableActiveStaysOutOfConfig()
    {
        zero.Active = "kaiba";
        await RunAsync();
        Assert.True(File.Exists(DeckFile("kaiba")));
        Assert.False(File.Exists(Config));
        Assert.Equal("kaiba", Record.BaseActive);
    }

    [Fact]
    public async Task SecondSyncWithNothingNewOnlyAsksState()
    {
        await RunAsync();
        server.Routes.Clear();
        var report = await RunAsync();
        Assert.Equal((SyncOutcome.Done, 0, 0), (report.Outcome, report.Written, report.Sent));
        Assert.Equal(["/api/sync/state"], server.Routes);
    }

    [Fact]
    public async Task GameSaveIsPushedFromItsVersion()
    {
        await RunAsync();
        string version = zero.Find("deck1")!.Version;
        GameSaves("deck1", 41);
        byte[] saved = File.ReadAllBytes(DeckFile("deck1"));
        var report = await RunAsync();
        var change = Changes().Single();
        Assert.Equal(("save", "deck1", version), ((string)change["op"]!, (string)change["name"]!, (string)change["base"]!));
        Assert.Equal(41, zero.Find("deck1")!.Main.Length);
        Assert.Equal(saved, File.ReadAllBytes(DeckFile("deck1")));
        Assert.Equal(zero.Find("deck1")!.Version, Record.Decks["deck1"].Version);
        Assert.Equal(1, report.Sent);
    }

    [Fact]
    public async Task PadBytesAloneAreNoChange()
    {
        await RunAsync();
        byte[] file = File.ReadAllBytes(DeckFile("deck1"));
        file[3] = 0x7F;
        File.WriteAllBytes(DeckFile("deck1"), file);
        await RunAsync();
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task NewGameDeckIsPushedWithNoBase()
    {
        await RunAsync();
        GameSaves("joey", 40);
        await RunAsync();
        var change = Changes().Single();
        Assert.Equal(("save", "joey"), ((string)change["op"]!, (string)change["name"]!));
        Assert.Null((string?)change["base"]);
        Assert.NotNull(zero.Find("joey"));
        Assert.Equal(zero.Find("joey")!.Version, Record.Decks["joey"].Version);
    }

    [Fact]
    public async Task ServerChangeIsWritten()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        await RunAsync();
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task BothChangedKeepsBoth()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        string game = HashOf(DeckFile("kaiba"))!;
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(game, HashOf(DeckFile("kaiba~2")));
        Assert.Equal(game, HashOf(zero.Find("kaiba~2")!));
        Assert.Equal(zero.Find("kaiba~2")!.Version, Record.Decks["kaiba~2"].Version);
    }

    [Fact]
    public async Task LostPushReplyMakesNoSecondCopy()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        byte[] game = File.ReadAllBytes(DeckFile("kaiba"));
        string kept = File.ReadAllText(Path.Combine(Launcher, SyncRecord.FileName));
        await RunAsync();
        File.WriteAllText(Path.Combine(Launcher, SyncRecord.FileName), kept);
        File.WriteAllBytes(DeckFile("kaiba"), game);
        File.Delete(DeckFile("kaiba~2"));
        int decks = zero.Decks.Count;
        await RunAsync();
        Assert.Equal(decks, zero.Decks.Count);
        Assert.Null(zero.Find("kaiba~3"));
        Assert.Equal(YdcFile.HashOf(game), HashOf(DeckFile("kaiba~2")));
    }

    [Fact]
    public async Task NoRoomForACopyKeepsTheGamesDeckHere()
    {
        await RunAsync();
        for (int n = 2; n <= 9; n++)
        {
            var copy = FakeSyncServer.Make("kaiba~" + n, 1, (ushort)(0xA00 + n));
            (copy.Born, copy.Rev) = (600 + n, 1);
            zero.Decks.Add(copy);
        }
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        string game = HashOf(DeckFile("kaiba"))!;
        var report = await RunAsync();
        Assert.Equal(1, report.KeptHere);
        Assert.Equal(game, HashOf(DeckFile("kaiba")));
        Assert.NotEqual(game, HashOf(zero.Find("kaiba")!));
    }

    [Fact]
    public async Task EmptyGameDeckGivesWayToTheServers()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 0);
        await RunAsync();
        Assert.Single(Changes());
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Null(zero.Find("kaiba~2"));
    }

    [Fact]
    public async Task UntouchedStarterGivesWay()
    {
        zero.Decks[0] = FakeSyncServer.Make("deck1", 40, 0x900, starter: true);
        zero.Decks[0].Born = 500;
        zero.Decks[0].Rev = 1;
        GameSaves("deck1", 40);
        string game = HashOf(DeckFile("deck1"))!;
        await RunAsync();
        Assert.Equal(game, HashOf(zero.Find("deck1")!));
        Assert.Null(zero.Find("deck1~2"));
        Assert.Equal(game, HashOf(DeckFile("deck1")));
    }

    [Fact]
    public async Task FirstSyncBacksTheFolderUp()
    {
        GameSaves("joey", 40);
        await RunAsync();
        string backups = Path.Combine(Launcher, DeckSync.BackupsFolder, "100123");
        string copy = Assert.Single(Directory.GetDirectories(backups));
        Assert.True(File.Exists(Path.Combine(copy, "joey.ydc")));
        await RunAsync();
        Assert.Single(Directory.GetDirectories(backups));
    }

    [Fact]
    public async Task GameDeleteIsPushed()
    {
        await RunAsync();
        string version = zero.Find("kaiba")!.Version;
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        var change = Changes().Single();
        Assert.Equal(("delete", "kaiba", version), ((string)change["op"]!, (string)change["name"]!, (string)change["base"]!));
        Assert.Null(zero.Find("kaiba"));
        Assert.False(Record.Decks.ContainsKey("kaiba"));
    }

    [Fact]
    public async Task DeleteOfADeckChangedElsewhereWritesItBack()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        Assert.NotNull(zero.Find("kaiba"));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public async Task VanishedFolderIsNeverDeckDeletes()
    {
        await RunAsync();
        Directory.Delete(Folder, recursive: true);
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal(2, zero.Decks.Count);
        Assert.True(File.Exists(DeckFile("deck1")));
        Assert.True(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ServerDeleteRemovesTheLaunchersOwnFile()
    {
        await RunAsync();
        zero.Erase("kaiba");
        await RunAsync();
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.False(Record.Decks.ContainsKey("kaiba"));
    }

    [Fact]
    public async Task ServerDeleteOfADeckTheGameChangedMakesItAgain()
    {
        await RunAsync();
        zero.Erase("kaiba");
        GameSaves("kaiba", 43);
        string game = HashOf(DeckFile("kaiba"))!;
        await RunAsync();
        Assert.Equal(game, HashOf(DeckFile("kaiba")));
        Assert.Equal(game, HashOf(zero.Find("kaiba")!));
    }

    [Fact]
    public async Task ServerDeleteLeavesAGameFileTheServerRefused()
    {
        await RunAsync();
        zero.Erase("kaiba");
        GameSaves("kaiba", 40, 0xF90);
        string game = HashOf(DeckFile("kaiba"))!;
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
        Assert.Equal(game, HashOf(DeckFile("kaiba")));
    }

    [Fact]
    public async Task FirstSyncSendsNoActiveBeforeItKnowsTheServers()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("kaiba"));
        ServerSaves("kaiba", 40);
        await RunAsync();
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "active");
        Assert.Equal("deck1", zero.Active);
    }

    [Fact]
    public async Task RenamedFolderStartsAgain()
    {
        await RunAsync();
        zero.NameHex = Convert.ToHexStringLower("Zed"u8.ToArray());
        string folder = Path.Combine(Saves, "profiles", "Zed");
        Directory.CreateDirectory(folder);
        File.Copy(DeckFile("deck1"), Path.Combine(folder, "deck1.ydc"));
        await RunAsync();
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.NotNull(zero.Find("kaiba"));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(Path.Combine(folder, "kaiba.ydc")));
        Assert.Equal("Zed", Record.Folder);
        string copy = Assert.Single(Directory.GetDirectories(Path.Combine(Launcher, DeckSync.BackupsFolder, "100123")));
        Assert.True(File.Exists(Path.Combine(copy, "deck1.ydc")));
    }

    [Theory]
    [InlineData("déck")]
    [InlineData("toolongname")]
    [InlineData("my deck")]
    public async Task NamesTheServerRefusesStayHere(string name)
    {
        await RunAsync();
        GameSaves(name, 40);
        var report = await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.True(File.Exists(DeckFile(name)));
        Assert.Equal(1, report.KeptHere);
    }

    [Fact]
    public async Task RefusedFileIsNotSentAgainUnchanged()
    {
        await RunAsync();
        GameSaves("odd", 40, 0xF90);
        var first = await RunAsync();
        Assert.Equal(1, first.KeptHere);
        Assert.Single(server.Pushes);
        await RunAsync();
        Assert.Single(server.Pushes);
        GameSaves("odd", 40, 0x200);
        await RunAsync();
        Assert.Equal(2, server.Pushes.Count);
        Assert.NotNull(zero.Find("odd"));
    }

    [Fact]
    public async Task ManyChangesAreSplitIntoPushes()
    {
        await RunAsync();
        for (int i = 0; i < 85; i++)
            GameSaves("n" + i, 1, (ushort)(0x100 + i));
        await RunAsync();
        Assert.Equal([80, 5], server.Pushes.Select(push => push["changes"]!.AsArray().Count));
        Assert.Equal(FakeSyncServer.DecksMost, zero.Decks.Count);
        server.Pushes.Clear();
        await RunAsync();
        Assert.Equal(85 + 2 - FakeSyncServer.DecksMost, Changes().Count);
    }

    [Fact]
    public async Task PushTooLargeForTheServerIsSentInHalves()
    {
        await RunAsync();
        for (int i = 0; i < 20; i++)
            GameSaves("n" + i, 40, (ushort)(0x100 + i * 0x40));
        server.BodyMost = 3000;
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(22, zero.Decks.Count);
        Assert.Equal(20, Changes().Count);
    }

    [Fact]
    public async Task RateLimitStopsAndTriesAgainLater()
    {
        await RunAsync();
        GameSaves("a", 40);
        GameSaves("b", 40, 0x600);
        server.ChangesLeft = 1;
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.RateLimited, report.Outcome);
        Assert.NotNull(zero.Find("a"));
        Assert.Null(zero.Find("b"));
        Assert.Equal(["/api/sync/state", "/api/sync/pull", "/api/sync/state", "/api/sync/push"], server.Routes);
        server.ChangesLeft = int.MaxValue;
        server.Pushes.Clear();
        ServerSaves("kaiba", 41);
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Empty(server.Pushes);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.True(File.Exists(DeckFile("b")));
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Equal("b", (string)Changes().Single()["name"]!);
    }

    [Fact]
    public async Task TooManyRequestsWaitsTheTimeItNames()
    {
        server.Answer = (HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "message": "...", "retry_after": 30}""");
        Assert.Equal(SyncOutcome.RateLimited, (await RunAsync()).Outcome);
        server.Answer = null;
        server.Routes.Clear();
        Assert.Equal(SyncOutcome.RateLimited, (await RunAsync()).Outcome);
        Assert.Empty(server.Routes);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.True(File.Exists(DeckFile("deck1")));
    }

    [Fact]
    public async Task RateLimitedDeleteStopsTheSync()
    {
        ServerHas("joey", 40);
        await RunAsync();
        File.Delete(DeckFile("deck1"));
        File.Delete(DeckFile("kaiba"));
        server.ChangesLeft = 1;
        server.Routes.Clear();
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.RateLimited, report.Outcome);
        Assert.Equal(["/api/sync/state", "/api/sync/pull", "/api/sync/push"], server.Routes);
        Assert.Equal(2, zero.Decks.Count);
        Assert.Equal(2, Record.Decks.Count);
    }

    [Fact]
    public async Task GameActiveChangeIsPushed()
    {
        ServerSaves("kaiba", 40);
        await RunAsync();
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("kaiba"));
        await RunAsync();
        var change = Changes().Single();
        Assert.Equal(("active", "kaiba", "deck1"), ((string)change["op"]!, (string)change["name"]!, (string)change["base_active"]!));
        Assert.Equal("kaiba", zero.Active);
        Assert.Equal("kaiba", Record.BaseActive);
    }

    [Fact]
    public async Task ActiveChosenElsewhereWins()
    {
        ServerSaves("kaiba", 40);
        await RunAsync();
        zero.Decks.Add(FakeSyncServer.Make("web", 40, 0x800));
        zero.Find("web")!.Born = 900;
        zero.Find("web")!.Rev = 1;
        zero.Active = "web";
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("kaiba"));
        await RunAsync();
        Assert.Equal("web", zero.Active);
        Assert.Equal("web\r\n", File.ReadAllText(Config));
    }

    [Fact]
    public async Task RefusedActiveStaysAndIsNotSentAgain()
    {
        await RunAsync();
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("kaiba"));
        await RunAsync();
        Assert.Single(Changes());
        Assert.Equal("deck1", zero.Active);
        Assert.Equal("kaiba\r\n", File.ReadAllText(Config));
        await RunAsync();
        Assert.Single(Changes());
        Assert.Equal("kaiba\r\n", File.ReadAllText(Config));
    }

    [Fact]
    public async Task ActiveNamedWithHighBytesStaysAcrossAPull()
    {
        await RunAsync();
        byte[] chosen = [0x82, 0xA0, 0x82, 0xA2, 0x0D, 0x0A];
        File.WriteAllBytes(Config, chosen);
        ServerSaves("kaiba", 40);
        zero.Active = "kaiba";
        await RunAsync();
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(chosen, File.ReadAllBytes(Config));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "active");
    }

    [Fact]
    public async Task EndedLinkForgetsTheToken()
    {
        server.Answer = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": "password"}""");
        var report = await RunAsync();
        Assert.Equal((SyncOutcome.Ended, "password"), (report.Outcome, report.Why));
        Assert.Null(LinkToken.Read(Launcher));
    }

    [Fact]
    public async Task SyncOffKeepsTheToken()
    {
        server.Answer = (HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""");
        Assert.Equal(SyncOutcome.Off, (await RunAsync()).Outcome);
        Assert.NotNull(LinkToken.Read(Launcher));
    }

    [Fact]
    public async Task CharactersThatMakeNoFolderAreSkipped()
    {
        var old = server.Add(7, "Old.", FakeSyncServer.Make("deck1", 40));
        old.FolderOk = false;
        await RunAsync();
        Assert.False(Directory.Exists(Path.Combine(Saves, "profiles", "Old.")));
        Assert.Null(SyncRecord.Load(Launcher).Of(7));
    }

    [Fact]
    public async Task GameRunningBuildsNoNewFolder()
    {
        await Sync(() => true).RunAsync(Saves);
        Assert.False(Directory.Exists(Folder));
        Assert.Empty(Directory.GetFiles(root, "*.ydc", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ServerNameThatWalksOutOfTheFolderWritesNothing()
    {
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/pull")
                reply["decks"]![1]!["name"] = "..\\x";
        };
        var report = await RunAsync();
        Assert.NotEqual(SyncOutcome.Done, report.Outcome);
        Assert.Empty(Directory.GetFiles(root, "*.ydc", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Saves, "profiles", "x.ydc")));
        Assert.False(File.Exists(Path.Combine(Saves, "x.ydc")));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task ServerNameThatWalksOutOfTheFolderInTheStateSkipsTheCharacter()
    {
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
                reply["characters"]![0]!["decks"]![0]!["name"] = "..\\x";
        };
        await RunAsync();
        Assert.Equal(["/api/sync/state"], server.Routes);
        Assert.Empty(Directory.GetFiles(root, "*.ydc", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task FiveCharactersAreNoSync()
    {
        for (int id = 1; id <= 4; id++)
            server.Add(id, "Extra" + id);
        var report = await RunAsync();
        Assert.NotEqual(SyncOutcome.Done, report.Outcome);
        Assert.Equal(["/api/sync/state"], server.Routes);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task RefusedCharacterIsToldAndKeepsItsRecord()
    {
        await RunAsync();
        zero.NameHex = Convert.ToHexStringLower("CON"u8.ToArray());
        server.Routes.Clear();
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(SyncNoteKind.Skipped, Assert.Single(report.Notes).Kind);
        Assert.Equal(["/api/sync/state"], server.Routes);
        Assert.NotNull(SyncRecord.Load(Launcher).Of(100123));
        Assert.False(Directory.Exists(Path.Combine(Saves, "profiles", "CON")));
        Assert.True(File.Exists(DeckFile("deck1")));
    }

    [Fact]
    public async Task CaseFoldTwinsAreBothSkipped()
    {
        server.Add(100124, "ZERO", FakeSyncServer.Make("deck1", 40));
        server.Add(100125, "Kaiba", FakeSyncServer.Make("deck1", 40));
        var report = await RunAsync();
        Assert.Equal(2, report.Notes.Count(note => note.Kind == SyncNoteKind.Skipped));
        Assert.False(Directory.Exists(Folder));
        Assert.True(File.Exists(Path.Combine(Saves, "profiles", "Kaiba", "deck1.ydc")));
    }

    [Fact]
    public async Task OddCharacterEntryIsLeftAloneWithItsRecord()
    {
        await RunAsync();
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
                reply["characters"]![0]!["folder_ok"] = "yes";
        };
        server.Routes.Clear();
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Empty(report.Notes);
        Assert.Equal(["/api/sync/state"], server.Routes);
        Assert.NotNull(SyncRecord.Load(Launcher).Of(100123));
        Assert.True(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task SaveFolderThatIsALinkIsNoFolder()
    {
        string elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Assert.True(Junction.Make(Saves, elsewhere));
        try
        {
            Assert.Equal(SyncOutcome.NoFolder, (await RunAsync()).Outcome);
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally
        {
            Directory.Delete(Saves);
        }
    }

    [Fact]
    public async Task ProfilesFolderThatIsALinkIsNotFollowed()
    {
        string elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateDirectory(Saves);
        Assert.True(Junction.Make(Path.Combine(Saves, "profiles"), elsewhere));
        try
        {
            var report = await RunAsync();
            Assert.Equal(SyncNoteKind.Skipped, Assert.Single(report.Notes).Kind);
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally
        {
            Directory.Delete(Path.Combine(Saves, "profiles"));
        }
    }

    [Fact]
    public async Task DeckLeftOutOfAPullIsNotDeleted()
    {
        await RunAsync();
        ServerSaves("deck1", 41);
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/pull")
                reply["decks"] = new System.Text.Json.Nodes.JsonArray(reply["decks"]!.AsArray().Where(deck => (string)deck!["name"]! == "deck1")
                                                                                      .Select(deck => deck!.DeepClone()).ToArray());
        };
        await RunAsync();
        Assert.True(File.Exists(DeckFile("kaiba")));
        Assert.Equal(zero.Find("deck1")!.File, File.ReadAllBytes(DeckFile("deck1")));
    }

    [Fact]
    public async Task UnreadableFileIsLeftAlone()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(DeckFile("deck1"), [9, 9, 9]);
        await RunAsync();
        Assert.Equal(new byte[] { 9, 9, 9 }, File.ReadAllBytes(DeckFile("deck1")));
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task ServerChangeIsBackedUpBeforeItIsWritten()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        ServerSaves("kaiba", 45);
        await RunAsync();
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Assert.Single(Directory.GetDirectories(Backups)), "kaiba.ydc")));
    }

    [Fact]
    public async Task ServerDeleteIsBackedUpBeforeTheFileGoes()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        zero.Erase("kaiba");
        await RunAsync();
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Assert.Single(Directory.GetDirectories(Backups)), "kaiba.ydc")));
    }

    [Fact]
    public async Task ChosenActiveBacksUpTheConfig()
    {
        await RunAsync();
        zero.Decks.Add(FakeSyncServer.Make("web", 40, 0x800));
        zero.Find("web")!.Born = 900;
        zero.Find("web")!.Rev = 1;
        zero.Active = "web";
        await RunAsync();
        Assert.Equal("web\r\n", File.ReadAllText(Config));
        Assert.Equal("deck1\r\n", File.ReadAllText(Path.Combine(Assert.Single(Directory.GetDirectories(Backups)), "config.txt")));
    }

    [Fact]
    public async Task FileChangedBeforeTheWriteIsKeptAndNotRecorded()
    {
        await RunAsync();
        string version = Record.Decks["kaiba"].Version;
        ServerSaves("kaiba", 45);
        int calls = 0;
        var report = await Sync(() =>
        {
            clock.Advance(RecentCheck.Fresh);
            if (++calls == 2)
                GameSaves("kaiba", 43);
            return false;
        }).RunAsync(Saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(43, YdcFile.Decode(File.ReadAllBytes(DeckFile("kaiba")), out _)!.Main.Length);
        Assert.Equal(version, Record.Decks["kaiba"].Version);
        Assert.Empty(report.Notes);
    }

    [Fact]
    public async Task BackupFailureIsToldAndTheDeckKept()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        string version = Record.Decks["kaiba"].Version;
        Directory.CreateDirectory(Path.GetDirectoryName(Backups)!);
        File.WriteAllText(Backups, "not a folder");
        ServerSaves("kaiba", 45);
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(before, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(version, Record.Decks["kaiba"].Version);
        Assert.Equal(new SyncNote(SyncNoteKind.BackupFailed, "kaiba"), Assert.Single(report.Notes));
    }

    [Fact]
    public async Task ReadOnlyDeckIsNotUpdatedAndTold()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.ReadOnly);
        ServerSaves("kaiba", 45);
        var report = await RunAsync();
        Assert.Equal(before, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(new SyncNote(SyncNoteKind.NotUpdated, Count: 1), Assert.Single(report.Notes));
    }

    [Fact]
    public async Task StrayNewFilesOfTheLauncherAreRemoved()
    {
        await RunAsync();
        File.WriteAllBytes(DeckFile("kaiba") + ".new", [1]);
        File.WriteAllBytes(Config + ".new", [1]);
        File.WriteAllBytes(Path.Combine(Folder, "notes.txt.new"), [1]);
        await RunAsync();
        Assert.Equal(["config.txt", "deck1.ydc", "kaiba.ydc", "notes.txt.new"],
                     Directory.GetFiles(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DeckTheGameHasOpenIsStillRead()
    {
        await RunAsync();
        GameSaves("joey", 40);
        using var open = new FileStream(DeckFile("joey"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var report = await RunAsync();
        Assert.Empty(report.Notes);
        Assert.NotNull(zero.Find("joey"));
    }

    [Fact]
    public async Task ZeroLengthFileIsNeverPushed()
    {
        await RunAsync();
        File.WriteAllBytes(DeckFile("joey"), []);
        var report = await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal(new SyncNote(SyncNoteKind.Damaged, "joey"), Assert.Single(report.Notes));
        Assert.Empty(File.ReadAllBytes(DeckFile("joey")));
    }

    [Fact]
    public async Task ShortFileIsToldAndNothingIsWrittenOverIt()
    {
        await RunAsync();
        File.WriteAllBytes(DeckFile("kaiba"), [1, 2, 3]);
        ServerSaves("kaiba", 45);
        var report = await RunAsync();
        Assert.Equal(new SyncNote(SyncNoteKind.Damaged, "kaiba"), Assert.Single(report.Notes));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(server.Pushes);
        Assert.Empty(Directory.Exists(Backups) ? Directory.GetDirectories(Backups) : []);
    }

    [Fact]
    public async Task DamagedFileWithANameThatDoesNotSyncIsLeftOutNotDamaged()
    {
        await RunAsync();
        File.WriteAllBytes(Path.Combine(Folder, "long deck name.ydc"), [1, 2, 3]);
        var report = await RunAsync();
        Assert.Equal(new SyncNote(SyncNoteKind.LeftOut, Count: 1), Assert.Single(report.Notes));
    }

    [Fact]
    public async Task RecordKeepsTheRootTheNameAndTheTimes()
    {
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Equal(Path.GetFullPath(Saves), record.Root);
        var zeroRecord = record.Of(100123)!;
        Assert.Equal("5a65726f", zeroRecord.NameHex);
        Assert.True(zeroRecord.IsBound);
        Assert.Equal(File.GetLastWriteTimeUtc(DeckFile("kaiba")), zeroRecord.Decks["kaiba"].Mtime!.Value.UtcDateTime);
    }

    [Fact]
    public async Task WaitFromTheServerIsCappedAtAnHour()
    {
        server.Answer = (HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "message": "...", "retry_after": 999999}""");
        Assert.Equal(SyncOutcome.RateLimited, (await RunAsync()).Outcome);
        server.Answer = null;
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task StoredWaitFarAheadOfTheClockIsIgnored()
    {
        var record = new SyncRecord { NotBefore = clock.GetUtcNow().AddDays(1), PushNotBefore = clock.GetUtcNow().AddDays(1) };
        record.Save(Launcher);
        Assert.Equal(SyncOutcome.Done, (await RunAsync()).Outcome);
        Assert.Null(SyncRecord.Load(Launcher).NotBefore);
        GameSaves("joey", 40);
        await RunAsync();
        Assert.NotNull(zero.Find("joey"));
    }

    [Fact]
    public async Task GameStartedMidPassKeepsOverwritesAndNewDecksBack()
    {
        await RunAsync();
        byte[] before = File.ReadAllBytes(DeckFile("kaiba"));
        ServerSaves("kaiba", 45);
        zero.Decks.Add(FakeSyncServer.Make("web", 40, 0x800));
        zero.Find("web")!.Born = 900;
        zero.Find("web")!.Rev = 1;
        var report = await Sync(() => true).RunAsync(Saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Equal(before, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("web")));
        Assert.NotEqual(zero.Find("kaiba")!.Version, Record.Decks["kaiba"].Version);
    }

    [Fact]
    public async Task KeptBothIsToldWithItsCopy()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        GameSaves("kaiba", 42);
        var report = await RunAsync();
        var note = Assert.Single(report.Notes, note => note.Kind == SyncNoteKind.KeptBoth);
        Assert.Equal(("kaiba", "kaiba~2"), (note.Name, note.Text));
    }

    [Fact]
    public async Task ARefusedDeckIsToldInTheServersWords()
    {
        server.Tamper = (path, reply) =>
        {
            if (path != "/api/sync/push")
                return;
            foreach (var result in reply["results"]!.AsArray())
                result!["message"] = "The deck holds a card the game has no number for, so it is not written as a file.";
        };
        GameSaves("joey", 5, 0xFA5);
        var report = await RunAsync();
        var note = Assert.Single(report.Notes, note => note.Kind == SyncNoteKind.Refused);
        Assert.Equal(("joey", "The deck holds a card the game has no number for, so it is not written as a file."), (note.Name, note.Text));
    }

    [Fact]
    public async Task ARateLimitIsNotToldAsARefusedDeck()
    {
        await RunAsync();
        GameSaves("joey", 40);
        server.ChangesLeft = 0;
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.RateLimited, report.Outcome);
        Assert.DoesNotContain(report.Notes, note => note.Kind == SyncNoteKind.Refused);
    }

    [Fact]
    public async Task AnEndedLinkRecordsWhyAndKeepsTheCharacters()
    {
        await RunAsync();
        server.Answer = (HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": "password"}""");
        var report = await RunAsync();
        Assert.Equal((SyncOutcome.Ended, "password"), (report.Outcome, report.Why));
        var record = SyncRecord.Load(Launcher);
        Assert.Equal(("password", clock.GetUtcNow()), (record.EndedWhy, record.EndedAt));
        Assert.Null(record.Label);
        Assert.NotNull(record.Of(100123));
        Assert.Equal(2, record.Of(100123)!.Decks.Count);
        Assert.Null(LinkToken.Read(Launcher));
    }

    [Theory]
    [InlineData("""{"ok": false, "error": "link_ended", "why": null}""")]
    [InlineData("""{"ok": false, "error": "link_ended", "why": "a reason that is much too long to be one of the server's"}""")]
    [InlineData("""{"ok": false, "error": "link_ended"}""")]
    public async Task AnEndedLinkWithNoUsableReasonRecordsNone(string body)
    {
        server.Answer = (HttpStatusCode.Unauthorized, body);
        await RunAsync();
        var record = SyncRecord.Load(Launcher);
        Assert.Null(record.EndedWhy);
        Assert.NotNull(record.EndedAt);
    }
}
