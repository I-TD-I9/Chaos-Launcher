using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task ALongGoneRemoveThatIsRefusedStaysOwed()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.ReadOnly);
        await RunAsync();
        Assert.Empty(Changes());
        clock.Advance(TimeSpan.FromHours(1));
        await RunAsync();
        Assert.Empty(Changes());
        Assert.True(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ALongGoneRemoveRefusedOnceIsDoneWhenTheFileIsFree()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.ReadOnly);
        await RunAsync();
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.Normal);
        clock.Advance(TimeSpan.FromHours(1));
        await RunAsync();
        Assert.Empty(Changes());
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task AReadOnlyConfigHasNoDeckLine()
    {
        ServerHas("joey", 40);
        await RunAsync();
        zero.Active = "joey";
        File.SetAttributes(Config, FileAttributes.ReadOnly);
        var report = await RunAsync();
        Assert.Equal(ConfigText("deck1"), File.ReadAllBytes(Config));
        Assert.Empty(report.Notes);
    }

    [Fact]
    public async Task AGoodExitPassDropsTheStatusLineOfThePlayPass()
    {
        await RunAsync();
        var sync = Sync();
        var shown = sync.KeepLines(Messages.Play(new SyncReport(SyncOutcome.TimedOut), true, false, new HashSet<string>()));
        Assert.Single(shown);
        var exit = sync.KeepLines(Messages.Play(new SyncReport(SyncOutcome.Done), false, false, new HashSet<string>()), true);
        Assert.Empty(exit);
        Assert.Empty(Sync().KeptLines());
    }

    [Fact]
    public async Task AGoodExitPassKeepsTheNoteLinesOfThePlayPass()
    {
        await RunAsync();
        var sync = Sync();
        var note = new SyncReport(SyncOutcome.Done) { Notes = [new SyncNote(SyncNoteKind.KeptBoth, "kaiba", Text: "kaiba 2")] };
        var shown = sync.KeepLines(Messages.Play(note, true, false, new HashSet<string>()), true);
        Assert.Single(shown);
        var exit = sync.KeepLines(Messages.Play(new SyncReport(SyncOutcome.Done), false, false, new HashSet<string>()), true);
        Assert.Equal(shown, exit);
    }

    [Fact]
    public async Task ALongGoneDeckStaysGoneWhenItsFileCannotBeRead()
    {
        await RunAsync();
        zero.Decks.Remove(zero.Find("kaiba")!);
        clock.Advance(TimeSpan.FromDays(29));
        using (new FileStream(DeckFile("kaiba"), FileMode.Open, FileAccess.Read, FileShare.None))
            await RunAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await RunAsync();
        Assert.Empty(Changes());
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public async Task ARefusedRemoveOutlivesTheDeletedRow()
    {
        await RunAsync();
        zero.Erase("kaiba");
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.ReadOnly);
        await RunAsync();
        for (int day = 0; day < 31; day++)
        {
            clock.Advance(TimeSpan.FromDays(1));
            if (day == 29)
                zero.Trash.Clear();
            await RunAsync();
        }
        await RunAsync();
        Assert.Empty(Changes());
        Assert.True(File.Exists(DeckFile("kaiba")));
    }
}
