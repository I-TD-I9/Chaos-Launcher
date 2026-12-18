using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task ADeckDeletedHereIsKeptFromTheServerBeforeTheDeleteIsSent()
    {
        await RunAsync();
        byte[] theirs = zero.Find("kaiba")!.File;
        File.Delete(DeckFile("kaiba"));
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
        string copy = Assert.Single(Directory.GetDirectories(Backups));
        Assert.Equal(theirs, File.ReadAllBytes(Path.Combine(copy, "kaiba.ydc")));
    }

    [Fact]
    public async Task ADeleteWaitsWhenTheDeckCannotBeKeptFirst()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        Directory.CreateDirectory(Path.GetDirectoryName(Backups)!);
        File.WriteAllText(Backups, "not a folder");
        var report = await RunAsync();
        Assert.NotNull(zero.Find("kaiba"));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        Assert.Contains(report.Notes, note => note is { Kind: SyncNoteKind.BackupFailed, Name: "kaiba" });
        File.Delete(Backups);
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
    }

    [Fact]
    public async Task ADeleteWaitsWhenTheServerWillNotGiveTheDeckBack()
    {
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        server.Tamper = (path, reply) =>
        {
            if (path == "/api/sync/pull")
                reply["ok"] = false;
        };
        await RunAsync();
        Assert.NotNull(zero.Find("kaiba"));
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
        server.Tamper = null;
        await RunAsync();
        Assert.Null(zero.Find("kaiba"));
    }
}
