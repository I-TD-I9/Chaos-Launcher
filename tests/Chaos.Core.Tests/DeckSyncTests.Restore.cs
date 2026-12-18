using Chaos.Sync;

namespace Chaos.Tests;

public sealed partial class DeckSyncTests
{
    [Fact]
    public async Task ServerBehindRecordNeverOverwritesLocal()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        await RunAsync();
        string newer = HashOf(DeckFile("kaiba"))!;
        var deck = zero.Find("kaiba")!;
        deck.Rev = 1;
        deck.Main = [.. Enumerable.Range(0x300, 20).Select(n => (ushort)n)];
        await RunAsync();
        Assert.Contains(zero.Decks, stored => HashOf(stored) == newer);
        Assert.Equal(newer, HashOf(DeckFile("kaiba~2")));
        Assert.Contains(Directory.GetFiles(Backups, "kaiba.ydc", SearchOption.AllDirectories), copy => HashOf(copy) == newer);
        Assert.Equal(zero.Find("kaiba~2")!.Version, Record.Decks["kaiba~2"].Version);
    }

    [Fact]
    public async Task ARestoredServerSendsTheDecksUpAgainInsteadOfDeletingThem()
    {
        ServerHas("one", 40);
        ServerHas("two", 40, 0xA00);
        await RunAsync();
        zero.Decks.RemoveAll(stored => stored.Name is "one" or "two");
        var report = await RunAsync();
        Assert.True(File.Exists(DeckFile("one")));
        Assert.True(File.Exists(DeckFile("two")));
        Assert.Equal(2, Changes().Count(change => (string)change["op"]! == "save" && change["base"] is null));
        Assert.NotNull(zero.Find("one"));
        Assert.NotNull(zero.Find("two"));
        Assert.Equal(zero.Find("one")!.Version, Record.Decks["one"].Version);
        Assert.DoesNotContain(report.Notes, note => note.Kind == SyncNoteKind.Removed);
    }

    [Fact]
    public async Task ServerBehindADeckWeDeletedHereIsBroughtBack()
    {
        await RunAsync();
        ServerSaves("kaiba", 45);
        await RunAsync();
        File.Delete(DeckFile("kaiba"));
        zero.Find("kaiba")!.Rev = 1;
        await RunAsync();
        Assert.Empty(server.Pushes);
        Assert.Equal(zero.Find("kaiba")!.File, File.ReadAllBytes(DeckFile("kaiba")));
    }
}
