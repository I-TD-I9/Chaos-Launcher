using Chaos.Sync;

namespace Chaos.Tests;

public sealed class SyncRecordTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-record-" + Guid.NewGuid().ToString("N"));
    static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    public SyncRecordTests() => Directory.CreateDirectory(root);

    public void Dispose() => Directory.Delete(root, recursive: true);

    void Write(string text) => File.WriteAllText(Path.Combine(root, SyncRecord.FileName), text);

    [Fact]
    public void OldFileLoadsAndCountsAsBound()
    {
        Write("""
            {"label": "Den PC", "characters": {"1": {"folder": "Zero", "activeSeen": true, "baseActive": "deck1",
             "decks": {"deck1": {"version": "7.3", "hash": "ab"}}, "refused": {"x": "cd"}}}}
            """);
        var record = SyncRecord.Load(root);
        var zero = record.Of(1)!;
        Assert.True(zero.IsBound);
        Assert.Null(zero.Bound);
        Assert.Null(record.Root);
        Assert.False(record.Session.Open);
        Assert.Empty(zero.Held);
        Assert.Null(zero.ConfigSeen);
        Assert.Null(zero.Decks["deck1"].Mtime);
        Assert.Equal("7.3", zero.Decks["DECK1"].Version);
    }

    [Fact]
    public void UnknownFieldsIgnored()
    {
        Write("""{"later": {"x": 1}, "root": "C:\\Saves", "characters": {"1": {"folder": "Zero", "other": [1, 2], "decks": {}}}}""");
        var record = SyncRecord.Load(root);
        Assert.Equal("C:\\Saves", record.Root);
        Assert.Equal("Zero", record.Of(1)!.Folder);
    }

    [Fact]
    public void NewFieldsRoundTrip()
    {
        var record = new SyncRecord { Root = "C:\\Saves", Names = ["Zero"], Lines = ["a", "b"] };
        record.Session.Open = true;
        var zero = record.Start(100123, "Zero", "5a65726f");
        zero.Bound = false;
        zero.ConfigSeen = "kaiba";
        zero.Held["big"] = "ab";
        zero.Decks["kaiba"] = new DeckRecord { Version = "9.1", Hash = "cd", Mtime = Now, Ack = "ef", Sent = "01" };
        record.Save(root);

        var read = SyncRecord.Load(root);
        Assert.Equal(("C:\\Saves", true), (read.Root, read.Session.Open));
        Assert.Equal(["Zero"], read.Names);
        Assert.Equal(["a", "b"], read.Lines);
        var back = read.Of(100123)!;
        Assert.Equal(("Zero", "5a65726f", false, "kaiba"), (back.Folder, back.NameHex, back.Bound, back.ConfigSeen));
        Assert.False(back.IsBound);
        Assert.Equal("ab", back.Held["BIG"]);
        var deck = back.Decks["KAIBA"];
        Assert.Equal(("9.1", "cd", Now, "ef", "01"), (deck.Version, deck.Hash, deck.Mtime, deck.Ack, deck.Sent));
    }

    [Fact]
    public void StartedCharacterIsBound()
    {
        var zero = new SyncRecord().Start(1, "Zero", "5a65726f");
        Assert.True(zero.Bound);
        Assert.True(zero.IsBound);
    }

    [Fact]
    public void NamesSurviveARestartAndNoneIsNotKnown()
    {
        new SyncRecord { Names = [] }.Save(root);
        Assert.Empty(SyncRecord.Load(root).Names!);
        new SyncRecord().Save(root);
        Assert.Null(SyncRecord.Load(root).Names);
    }

    [Fact]
    public void OddNamesAndLinesAreCutDown()
    {
        File.WriteAllText(Path.Combine(root, SyncRecord.FileName),
            """{"names": ["a", null, "b", "c", "d", "e"], "lines": ["1", "2", "3", "4", null]}""");
        var read = SyncRecord.Load(root);
        Assert.Equal(SyncApi.CharactersMost, read.Names!.Count);
        Assert.Equal(Messages.LinesMost, read.Lines!.Count);
        File.WriteAllText(Path.Combine(root, SyncRecord.FileName), """{"lines": []}""");
        Assert.Null(SyncRecord.Load(root).Lines);
    }

    [Fact]
    public void FutureNotBeforeIgnored()
    {
        new SyncRecord { NotBefore = Now.AddHours(2), PushNotBefore = Now.AddMinutes(30) }.Save(root);
        var read = SyncRecord.Load(root, Now);
        Assert.Null(read.NotBefore);
        Assert.Equal(Now.AddMinutes(30), read.PushNotBefore);
        new SyncRecord { NotBefore = Now.AddMinutes(30), PushNotBefore = Now.AddHours(2) }.Save(root);
        read = SyncRecord.Load(root, Now);
        Assert.Equal(Now.AddMinutes(30), read.NotBefore);
        Assert.Null(read.PushNotBefore);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("""{"characters": null, "session": null}""")]
    public void DamagedFileIsBlank(string text)
    {
        Write(text);
        var record = SyncRecord.Load(root);
        Assert.Empty(record.Characters);
        Assert.Null(record.Root);
        Assert.False(record.Session.Open);
    }
}
