using System.Net;
using Chaos.Sync;

namespace Chaos.Tests;

public sealed class ProfileFillTests : IDisposable
{
    static readonly Uri Api = ServerEndpoints.Public.Api;
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-profilefill-" + Guid.NewGuid().ToString("N"));
    readonly FakeSyncServer server = new();
    readonly ManualClock clock = new();
    readonly FakeSyncServer.Character zero;

    public ProfileFillTests()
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
    string Profiles => Path.Combine(Saves, "profiles");
    string Folder => Path.Combine(Profiles, "Zero");
    string Stage => Path.Combine(Saves, ProfileFill.BuildFolder);

    SyncApi Sync() => new(new HttpClient(server), Api, clock);

    ProfileFill Fill() => new(Sync(), Launcher, clock);

    DeckSync Pass(Func<bool>? gameRunning = null) => new(Sync(), Launcher, clock, gameRunning);

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 2000 && !done(); i++)
            await Task.Delay(5);
        Assert.True(done());
    }

    async Task Tick(TimeSpan expected)
    {
        await Until(() => clock.NextDue(TimeSpan.FromMinutes(20)) == expected);
        clock.Advance(expected);
    }

    SyncRecord Record => SyncRecord.Load(Launcher);

    static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(folder, path), File.ReadAllBytes);

    [Fact]
    public async Task ANewPcGetsTheWholeFolderWithItsConfig()
    {
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done, 1), report);
        Assert.Equal(zero.Find("deck1")!.File, File.ReadAllBytes(Path.Combine(Folder, "deck1.ydc")));
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(Path.Combine(Folder, "kaiba.ydc")));
        Assert.Equal("deck1\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Folder, "config.txt")));
        Assert.False(Directory.Exists(Stage));
        Assert.Equal(["Zero"], Record.Names);
        var rec = Record.Of(100123)!;
        Assert.Equal(("Zero", true), (rec.Folder, rec.ActiveSeen));
        Assert.Equal(zero.Find("deck1")!.Version, rec.Decks["deck1"].Version);
        Assert.Equal("deck1", rec.BaseActive);
        Assert.NotNull(rec.Created);
    }

    [Fact]
    public async Task TheNextPassFindsNothingToDoAndNoCopy()
    {
        await Fill().RunAsync(Saves);
        var report = await Pass().RunAsync(Saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.Empty(server.Pushes);
        Assert.Equal(0, report.Written);
        Assert.Equal(2, zero.Decks.Count);
        Assert.Empty(Directory.GetFiles(Folder, "*~*"));
    }

    [Fact]
    public async Task NoActiveDeckLeavesAnEmptyConfig()
    {
        zero.Active = null;
        await Fill().RunAsync(Saves);
        Assert.Empty(File.ReadAllBytes(Path.Combine(Folder, "config.txt")));
        Assert.True(File.Exists(Path.Combine(Folder, "deck1.ydc")));
    }

    [Fact]
    public async Task AnUnplayableActiveDeckLeavesAnEmptyConfig()
    {
        zero.Active = "kaiba";
        await Fill().RunAsync(Saves);
        Assert.Empty(File.ReadAllBytes(Path.Combine(Folder, "config.txt")));
    }

    [Fact]
    public async Task OnlyCharactersWithDecksAndNoFolderAreFilled()
    {
        server.Add(100200, "Kaiba", FakeSyncServer.Make("blue", 40, 0xD00));
        server.Add(100300, "Joey");
        Directory.CreateDirectory(Path.Combine(Profiles, "Kaiba"));
        File.WriteAllText(Path.Combine(Profiles, "Kaiba", "blue.ydc"), "mine");
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done, 1, 1), report);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Profiles, "Kaiba", "blue.ydc")));
        Assert.False(Directory.Exists(Path.Combine(Profiles, "Joey")));
        Assert.Equal(["Zero", "Kaiba", "Joey"], Record.Names);
    }

    [Fact]
    public async Task AFolderTheGameMadeFirstIsNotTouched()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "config.txt"), []);
        var before = Snapshot(Folder);
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done, 0, 1), report);
        Assert.Equal(before.Keys, Snapshot(Folder).Keys);
        Assert.Empty(File.ReadAllBytes(Path.Combine(Folder, "config.txt")));
        Assert.False(Directory.Exists(Stage));
    }

    [Fact]
    public async Task NothingIsWrittenIntoAFolderThatExistsEvenWhenTheServerChanged()
    {
        await Fill().RunAsync(Saves);
        zero.Find("deck1")!.Main = [.. Enumerable.Range(0x600, 41).Select(n => (ushort)n)];
        zero.Find("deck1")!.Rev++;
        File.Delete(Path.Combine(Folder, "kaiba.ydc"));
        var before = Snapshot(Folder);
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done), report);
        var after = Snapshot(Folder);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, pair => Assert.Equal(pair.Value, after[pair.Key]));
        Assert.Empty(server.Pushes);
    }

    [Fact]
    public async Task AFolderThatAppearsBetweenTheBuildAndTheMoveIsLeftAlone()
    {
        var fill = Fill();
        fill.BeforeMove = folder =>
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "config.txt"), "game");
        };
        var report = await fill.RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done, 0, 1), report);
        Assert.Equal(["config.txt"], Directory.GetFiles(Folder).Select(Path.GetFileName));
        Assert.Equal("game", File.ReadAllText(Path.Combine(Folder, "config.txt")));
        Assert.False(Directory.Exists(Stage));
        Assert.Null(Record.Of(100123));
    }

    [Fact]
    public async Task ADeckThatCannotBeWrittenLeavesTheCharacterForLater()
    {
        var fill = Fill();
        fill.BeforeBuild = build => Directory.CreateDirectory(Path.Combine(build, "deck1.ydc"));
        var report = await fill.RunAsync(Saves);
        Assert.Equal(new FillReport(FillOutcome.Done, 0, 1), report);
        Assert.False(Directory.Exists(Folder));
        Assert.False(Directory.Exists(Stage));
        Assert.Null(Record.Of(100123));
        var again = await Fill().RunAsync(Saves);
        Assert.Equal(1, again.Placed);
    }

    [Fact]
    public async Task LeftoversAreRemovedAtTheStartAndAfterwards()
    {
        Directory.CreateDirectory(Path.Combine(Stage, "Old"));
        File.WriteAllText(Path.Combine(Stage, "Old", "half.ydc"), "half");
        await Fill().RunAsync(Saves);
        Assert.False(Directory.Exists(Stage));
        Assert.Equal(2, Directory.GetFiles(Folder, "*.ydc").Length);
        Directory.CreateDirectory(Path.Combine(Stage, "Old"));
        await Pass().RunAsync(Saves);
        Assert.False(Directory.Exists(Stage));
    }

    [Fact]
    public async Task AFileWhereTheBuildFolderGoesIsRemoved()
    {
        Directory.CreateDirectory(Saves);
        File.WriteAllText(Stage, "in the way");
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(1, report.Placed);
        Assert.False(File.Exists(Stage));
    }

    [Fact]
    public async Task ANameThatWalksOutOfTheProfilesFolderIsNotPlaced()
    {
        server.Characters.Clear();
        server.Add(5, "..", FakeSyncServer.Make("deck1", 40));
        server.Add(6, "con", FakeSyncServer.Make("deck1", 40));
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(0, report.Placed);
        Assert.False(File.Exists(Path.Combine(Profiles, "deck1.ydc")));
        Assert.False(File.Exists(Path.Combine(Saves, "deck1.ydc")));
        Assert.False(Directory.Exists(Stage));
    }

    [Fact]
    public async Task AFolderThatIsALinkOutOfTheProfilesIsNotFollowed()
    {
        string elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateDirectory(Saves);
        Junction.Make(Profiles, elsewhere);
        try
        {
            var report = await Fill().RunAsync(Saves);
            Assert.Equal(0, report.Placed);
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally
        {
            Directory.Delete(Profiles);
        }
    }

    [Fact]
    public async Task WithoutASecretNothingIsAsked()
    {
        LinkToken.Forget(Launcher);
        Assert.Equal(FillOutcome.NotLinked, (await Fill().RunAsync(Saves)).Outcome);
        Assert.Empty(server.Asked);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task NoneEndsTheWaitAtOnce()
    {
        server.LoginWord = "none";
        Assert.Equal(FillOutcome.NotLinked, (await Fill().RunAsync(Saves)).Outcome);
        Assert.Single(server.Asked);
        Assert.False(Directory.Exists(Folder));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"ok": false, "error": "rate_limited", "retry_after": 60}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"ok": false, "error": "launcher_outdated"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"ok": false, "error": "not_found"}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"ok": false, "error": "link_ended", "why": null}""")]
    public async Task AnAnswerThatIsNotAWordEndsTheWaitAtOnce(HttpStatusCode status, string body)
    {
        server.Answer = (status, body);
        Assert.Equal(FillOutcome.Refused, (await Fill().RunAsync(Saves)).Outcome);
        Assert.Single(server.Asked);
    }

    [Fact]
    public async Task ThreeFailuresInARowEndTheWait()
    {
        server.Answer = (HttpStatusCode.BadGateway, "");
        var run = Fill().RunAsync(Saves);
        await Tick(ProfileFill.Quick);
        await Tick(ProfileFill.Quick);
        Assert.Equal(FillOutcome.Unreachable, (await run).Outcome);
        Assert.Equal(3, server.Asked.Count);
    }

    [Fact]
    public async Task AGoodAnswerBetweenFailuresStartsTheCountAgain()
    {
        int asked = 0;
        server.Wait = (path, cancel) =>
        {
            if (path == "/api/sync/login" && ++asked is 1 or 2 or 4 or 5)
                throw new HttpRequestException();
            return Task.CompletedTask;
        };
        server.LoginWord = "waiting";
        var run = Fill().RunAsync(Saves);
        for (int i = 0; i < 5; i++)
            await Tick(ProfileFill.Quick);
        Assert.False(run.IsCompleted);
        server.LoginWord = "linked";
        await Tick(ProfileFill.Quick);
        Assert.Equal(FillOutcome.Done, (await run).Outcome);
    }

    [Fact]
    public async Task AsksEveryTwoSecondsForThreeMinutesThenEveryFiveForTenAndStops()
    {
        server.LoginWord = "waiting";
        var run = Fill().RunAsync(Saves);
        for (int i = 0; i < 90; i++)
            await Tick(ProfileFill.Quick);
        Assert.Equal(91, server.Asked.Count);
        Assert.False(run.IsCompleted);
        while (!run.IsCompleted)
        {
            await Until(() => run.IsCompleted || clock.NextDue(TimeSpan.FromMinutes(20)) == ProfileFill.Slow);
            if (!run.IsCompleted)
                clock.Advance(ProfileFill.Slow);
        }
        Assert.Equal(FillOutcome.Waiting, (await run).Outcome);
        Assert.Equal(174, server.Asked.Count);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task TheLoginComingMidWaitFillsTheFolder()
    {
        server.LoginWord = "waiting";
        var run = Fill().RunAsync(Saves);
        await Tick(ProfileFill.Quick);
        Assert.False(run.IsCompleted);
        server.LoginWord = "linked";
        await Tick(ProfileFill.Quick);
        Assert.Equal(new FillReport(FillOutcome.Done, 1), await run);
        Assert.True(File.Exists(Path.Combine(Folder, "deck1.ydc")));
    }

    [Fact]
    public async Task TheGameClosingStopsAWaitAtOnce()
    {
        server.LoginWord = "waiting";
        using var stop = new CancellationTokenSource();
        var run = Fill().RunAsync(Saves, stop.Token);
        await Tick(ProfileFill.Quick);
        stop.Cancel();
        Assert.Equal(FillOutcome.Stopped, (await run).Outcome);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task TheGameClosingDuringThePullLeavesNoFolderAndNoStage()
    {
        using var stop = new CancellationTokenSource();
        server.Wait = async (path, cancel) =>
        {
            if (path != "/api/sync/pull")
                return;
            stop.Cancel();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        var report = await Fill().RunAsync(Saves, stop.Token);
        Assert.Equal(FillOutcome.Stopped, report.Outcome);
        Assert.False(Directory.Exists(Folder));
        Assert.False(Directory.Exists(Stage));
        Assert.Null(Record.Of(100123));
    }

    [Fact]
    public async Task ABusyLockIsTriedFiveTimesThenGivenUp()
    {
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, ServerFiles.For(Api).Lock, Saves, out var held));
        using var other = held;
        var run = Fill().RunAsync(Saves);
        for (int i = 0; i < ProfileFill.LockTries; i++)
            await Tick(ProfileFill.LockWait);
        Assert.Equal(FillOutcome.Locked, (await run).Outcome);
        Assert.False(Directory.Exists(Folder));
        Assert.Empty(server.Routes);
    }

    [Fact]
    public async Task AFailingStateEndsTheFillWithoutAFolder()
    {
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/state")
                reply["ok"] = false;
        };
        Assert.Equal(FillOutcome.Refused, (await Fill().RunAsync(Saves)).Outcome);
        Assert.False(Directory.Exists(Folder));
    }

    SyncSchedule Schedule()
    {
        var api = Sync();
        return new SyncSchedule(new DeckSync(api, Launcher, clock), clock, fill: new ProfileFill(api, Launcher, clock));
    }

    [Fact]
    public async Task TheGameFirstLeavesTheDecksToTheExitPassAndTheLineSaysSo()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "config.txt"), []);
        var schedule = Schedule();
        schedule.GameStarted(Saves);
        schedule.StartFill(Saves);
        await Until(() => schedule.Filled is not null);
        Assert.Equal(new FillReport(FillOutcome.Done, 0, 1), schedule.Filled);
        Assert.False(File.Exists(Path.Combine(Folder, "deck1.ydc")));
        var report = await schedule.AfterExitAsync(Saves);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.True(File.Exists(Path.Combine(Folder, "deck1.ydc")));
        Assert.Equal("deck1\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Folder, "config.txt")));
        Assert.Contains(report.Notes, note => note.Kind == SyncNoteKind.Arrived);
    }

    [Fact]
    public async Task NoLineWhenTheFillPlacedTheFolderItself()
    {
        var schedule = Schedule();
        schedule.GameStarted(Saves);
        schedule.StartFill(Saves);
        await Until(() => schedule.Filled is not null);
        Assert.Equal(1, schedule.Filled!.Placed);
        var report = await schedule.AfterExitAsync(Saves);
        Assert.DoesNotContain(report.Notes, note => note.Kind == SyncNoteKind.Arrived);
    }

    [Fact]
    public async Task TheGameClosingStopsTheWaitAndTheExitPassGoesOn()
    {
        server.LoginWord = "waiting";
        var schedule = Schedule();
        schedule.GameStarted(Saves);
        schedule.StartFill(Saves);
        await Until(() => server.Asked.Count == 1);
        server.LoginWord = "linked";
        var report = await schedule.AfterExitAsync(Saves);
        Assert.Equal(FillOutcome.Stopped, schedule.Filled!.Outcome);
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.True(File.Exists(Path.Combine(Folder, "deck1.ydc")));
        Assert.DoesNotContain(report.Notes, note => note.Kind == SyncNoteKind.Arrived);
    }

    [Fact]
    public async Task OnlyOneFillRunsAtATimeAndNoneWithoutAGame()
    {
        server.LoginWord = "waiting";
        var schedule = Schedule();
        schedule.StartFill(Saves);
        Assert.Empty(server.Asked);
        schedule.GameStarted(Saves);
        schedule.StartFill(Saves);
        schedule.StartFill(Saves);
        await Until(() => server.Asked.Count == 1);
        await Task.Delay(50);
        Assert.Single(server.Asked);
        await schedule.AfterExitAsync(Saves);
    }

    [Fact]
    public async Task ARenamedCharacterIsLeftToThePass()
    {
        await Fill().RunAsync(Saves);
        Directory.Delete(Folder, recursive: true);
        var record = Record;
        record.Of(100123)!.Folder = "Zed";
        record.Save(Launcher);
        var report = await Fill().RunAsync(Saves);
        Assert.Equal(0, report.Placed);
        Assert.False(Directory.Exists(Folder));
    }
}
