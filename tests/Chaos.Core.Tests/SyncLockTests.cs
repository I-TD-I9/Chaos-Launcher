using Chaos.Sync;

namespace Chaos.Tests;

public sealed class SyncLockTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-synclock-" + Guid.NewGuid().ToString("N"));
    readonly FakeSyncServer server = new();
    readonly ManualClock clock = new();

    public SyncLockTests()
    {
        LinkToken.Write(Launcher, FakeSyncServer.Token);
        server.Add(100123, "Zero", FakeSyncServer.Make("deck1", 40)).Active = "deck1";
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    string Launcher => Path.Combine(root, "launcher");
    string Saves => Path.Combine(root, "saves");

    DeckSync Sync(string? launcher = null) =>
        new(new SyncApi(new HttpClient(server), ServerEndpoints.Public.Api, clock), launcher ?? Launcher, clock);

    [Fact]
    public async Task SecondInstanceSkipsAndStartsGame()
    {
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var first));
        using (first)
        {
            var report = await Sync().RunAsync(Saves);
            Assert.Equal(SyncOutcome.Locked, report.Outcome);
            Assert.Empty(server.Routes);
            Assert.False(Directory.Exists(Path.Combine(Saves, "profiles")));
        }
        Assert.Equal(SyncOutcome.Done, (await Sync().RunAsync(Saves)).Outcome);
    }

    [Fact]
    public async Task ALockedPassLeavesTheRecordAlone()
    {
        Directory.CreateDirectory(Launcher);
        string file = Path.Combine(Launcher, SyncRecord.FileName);
        File.WriteAllText(file, "{\"label\": \"kept\"}");
        var written = File.GetLastWriteTimeUtc(file);
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var first));
        using (first)
            await Sync().RunAsync(Saves);
        Assert.Equal("{\"label\": \"kept\"}", File.ReadAllText(file));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void ReleasedLockCanBeTakenAgain()
    {
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var first));
        Assert.Equal(LockState.Busy, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var second));
        Assert.Null(second);
        first!.Dispose();
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var third));
        third!.Dispose();
    }

    [Fact]
    public async Task AFailedPassReleasesTheLock()
    {
        using var stop = new CancellationTokenSource();
        server.Tamper = (path, _) => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sync().RunAsync(Saves, stop.Token));
        server.Tamper = null;
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var again));
        again!.Dispose();
    }

    [Fact]
    public async Task HeldAcrossAwait()
    {
        SyncLock? held = null;
        await Task.Run(() => Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out held)));
        await Task.Delay(20);
        await Task.Run(() => Assert.Equal(LockState.Busy, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out _)));
        await Task.Run(() => held!.Dispose());
        await Task.Run(() =>
        {
            Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var again));
            again!.Dispose();
        });
    }

    [Fact]
    public void SharedRootLockedInTheRoot()
    {
        string other = Path.Combine(root, "other launcher");
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var mine));
        using (mine)
        {
            Assert.True(File.Exists(Path.Combine(Saves, SyncLock.RootFileName)));
            Assert.Equal(LockState.Busy, SyncLock.Take(other, SyncLock.FileName, Saves, out var theirs));
            Assert.Null(theirs);
        }
        Assert.Equal(LockState.Taken, SyncLock.Take(other, SyncLock.FileName, Saves, out var after));
        after!.Dispose();
    }

    [Fact]
    public void ARootInsideTheLaunchersFolderNeedsNoLockOfItsOwn()
    {
        string inside = Path.Combine(Launcher, "Saves");
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, inside, out var held));
        using (held)
            Assert.False(File.Exists(Path.Combine(inside, SyncLock.RootFileName)));
    }

    [Fact]
    public void ALockMadeIntoAFolderStopsTheRoot()
    {
        Directory.CreateDirectory(Path.Combine(Saves, SyncLock.RootFileName));
        Assert.Equal(LockState.RootUnusable, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var held));
        Assert.Null(held);
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Path.Combine(Launcher, "Saves"), out var again));
        again!.Dispose();
    }

    [Fact]
    public async Task AnUnusableRootLockIsNoFolder()
    {
        Directory.CreateDirectory(Path.Combine(Saves, SyncLock.RootFileName));
        Assert.Equal(SyncOutcome.NoFolder, (await Sync().RunAsync(Saves)).Outcome);
        Assert.Empty(server.Routes);
    }

    [Fact]
    public void AnotherServerHasItsOwnLockFile()
    {
        var other = ServerFiles.For(new Uri("https://other.example/"));
        Assert.NotEqual(ServerFiles.For(ServerEndpoints.Public.Api).Lock, other.Lock);
        Assert.Equal(SyncLock.FileName, ServerFiles.For(ServerEndpoints.Public.Api).Lock);
        Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, SyncLock.FileName, Saves, out var mine));
        using (mine)
        {
            Assert.Equal(LockState.Taken, SyncLock.Take(Launcher, other.Lock, Path.Combine(Launcher, "Saves"), out var theirs));
            theirs!.Dispose();
        }
    }
}
