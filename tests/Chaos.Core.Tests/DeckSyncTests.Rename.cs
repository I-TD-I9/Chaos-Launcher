using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    static string Hex(string name) => Convert.ToHexStringLower(System.Text.Encoding.ASCII.GetBytes(name));

    string[] Profiles() => [.. Directory.GetDirectories(Path.Combine(Saves, "profiles")).Select(path => Path.GetFileName(path))];

    string Profile(string name) => Path.Combine(Saves, "profiles", name);

    [Fact]
    public async Task StaffRenameMovesFolderWhenFree()
    {
        await RunAsync();
        zero.NameHex = Hex("Zed");
        var report = await RunAsync();
        Assert.Equal(SyncOutcome.Done, report.Outcome);
        Assert.DoesNotContain("Zero", Profiles());
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "config.txt")));
        Assert.Empty(server.Pushes);
        Assert.Equal(("Zed", Hex("Zed")), (Record.Folder, Record.NameHex));
        Assert.True(Record.Decks.ContainsKey("deck1"));
        string copy = Assert.Single(Directory.GetDirectories(Backups));
        Assert.True(File.Exists(Path.Combine(copy, "deck1.ydc")));
    }

    [Fact]
    public async Task RenameWithBothFoldersIsFirstSync()
    {
        await RunAsync();
        zero.NameHex = Hex("Zed");
        Directory.CreateDirectory(Profile("Zed"));
        await RunAsync();
        Assert.Contains("Zero", Profiles());
        Assert.True(File.Exists(Path.Combine(Profile("Zero"), "deck1.ydc")));
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.Equal("Zed", Record.Folder);
        Assert.DoesNotContain(Changes(), change => (string)change["op"]! == "delete");
    }

    [Fact]
    public async Task RenameNotWhileRunning()
    {
        await RunAsync();
        zero.NameHex = Hex("Zed");
        await Sync(() => true).RunAsync(Saves);
        Assert.True(File.Exists(Path.Combine(Profile("Zero"), "deck1.ydc")));
        Assert.False(Directory.Exists(Profile("Zed")));
        Assert.Equal("Zero", Record.Folder);
        await RunAsync();
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.Equal("Zed", Record.Folder);
    }

    [Fact]
    public async Task CaseOnlyRenameUpdatesTheRecordOnly()
    {
        await RunAsync();
        zero.NameHex = Hex("ZERO");
        await RunAsync();
        Assert.Equal(("ZERO", Hex("ZERO")), (Record.Folder, Record.NameHex));
        Assert.Contains("Zero", Profiles());
        Assert.Empty(server.Pushes);
        Assert.False(Directory.Exists(Backups));
        Assert.True(File.Exists(DeckFile("deck1")));
    }

    [Fact]
    public async Task NewCharacterUnderTheOldNameStartsAsAStranger()
    {
        await RunAsync();
        zero.NameHex = Hex("Zed");
        var fresh = server.Add(200456, "Zero", FakeSyncServer.Make("mine", 40, 0xC00));
        await RunAsync();
        Assert.True(File.Exists(Path.Combine(Profile("Zero"), "deck1.ydc")));
        Assert.True(File.Exists(Path.Combine(Profile("Zero"), "mine.ydc")));
        Assert.Equal("Zed", SyncRecord.Load(Launcher).Of(100123)!.Folder);
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.Equal("Zero", SyncRecord.Load(Launcher).Of(200456)!.Folder);
        Assert.Equal(200456, fresh.Id);
        Assert.Equal(2, zero.Decks.Count);
    }

    [Fact]
    public async Task ARecordFrom093CannotFollowARename()
    {
        await RunAsync();
        var old = SyncRecord.Load(Launcher);
        old.Characters["100123"].NameHex = null;
        old.Save(Launcher);
        zero.NameHex = Hex("Zed");
        await RunAsync();
        Assert.Contains("Zero", Profiles());
        Assert.True(File.Exists(Path.Combine(Profile("Zed"), "deck1.ydc")));
        Assert.Equal("Zed", Record.Folder);
    }

    [Theory]
    [InlineData("Zero", "Zero", true, false, false, false, RenameStep.None)]
    [InlineData("Zero", "ZERO", true, true, false, false, RenameStep.CaseOnly)]
    [InlineData("Zero", "ZERO", false, false, true, true, RenameStep.CaseOnly)]
    [InlineData("Zero", "Zed", true, false, false, false, RenameStep.Move)]
    [InlineData("Zero", "Zed", false, false, false, false, RenameStep.FirstSync)]
    [InlineData("Zero", "Zed", true, true, false, false, RenameStep.FirstSync)]
    [InlineData("Zero", "Zed", true, false, false, true, RenameStep.FirstSync)]
    [InlineData("Zero", "Zed", true, false, true, false, RenameStep.Wait)]
    public void TheStepsOfARename(string old, string name, bool oldThere, bool newThere, bool running, bool taken, RenameStep step) =>
        Assert.Equal(step, Rename.Decide(old, name, oldThere, newThere, running, taken));
}
