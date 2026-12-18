using Chaos.Sync;

namespace Chaos.Tests;

public sealed class OutcomesTests
{
    static readonly DateTimeOffset Noon = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    static CharacterRecord Character() => new()
    {
        Folder = "Zero",
        ActiveSeen = true,
        BaseActive = "deck1",
        ConfigSeen = "deck1",
        Decks =
        {
            ["kaiba"] = new DeckRecord { Version = "101.1", Hash = "aa", Mtime = Noon, Sent = "bb" },
        },
    };

    static PushResult Answer(string op, string outcome, string? error = null, string? version = null, string? copy = null,
                             string? active = null, int? retry = null, string? message = null) =>
        new(op, "kaiba", outcome, version is null ? null : new SyncDeckVersion("kaiba", version),
            copy is null ? null : new SyncDeckVersion(copy, "104.1"), active, error, retry, message);

    [Theory]
    [InlineData("saved")]
    [InlineData("same")]
    public void SavedRecords(string outcome)
    {
        var rec = Character();
        rec.Refused["kaiba"] = "bb";
        rec.Held["kaiba"] = "bb";
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", outcome, version: "101.2"));
        var kept = rec.Decks["kaiba"];
        Assert.Equal(("101.2", "bb", (DateTimeOffset?)Noon), (kept.Version, kept.Hash, kept.Mtime));
        Assert.Null(kept.Sent);
        Assert.Empty(rec.Refused);
        Assert.Empty(rec.Held);
        Assert.Equal(new Outcome(), result);
    }

    [Fact]
    public void SavedUnderTheServersLetterCase()
    {
        var rec = Character();
        var result = new PushResult("save", "kaiba", "saved", new SyncDeckVersion("Kaiba", "101.2"));
        Outcomes.Save(rec, "kaiba", "bb", Noon, result);
        Assert.Equal(["Kaiba"], rec.Decks.Keys);
    }

    [Fact]
    public void SavedWithNoDeckLeavesTheLostAnswerMarker()
    {
        var rec = Character();
        Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "saved"));
        Assert.Equal("bb", rec.Decks["kaiba"].Sent);
        Assert.Equal("101.1", rec.Decks["kaiba"].Version);
    }

    [Fact]
    public void KeptServerIdleOverwrites()
    {
        var rec = Character();
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "kept_server", version: "101.3"));
        Assert.Equal((FileStep.Overwrite, "bb"), (result.File, result.Expected));
        Assert.Null(result.Note);
        Assert.Equal(("101.1", "aa"), (rec.Decks["kaiba"].Version, rec.Decks["kaiba"].Hash));
        Assert.Null(rec.Decks["kaiba"].Sent);
    }

    [Fact]
    public void KeptBothIdleWritesNoCopyAndNoRecordForIt()
    {
        var rec = Character();
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "kept_both", version: "101.3", copy: "kaiba~2"));
        Assert.Equal((FileStep.Overwrite, "bb"), (result.File, result.Expected));
        Assert.Equal(new SyncNote(SyncNoteKind.KeptBoth, "kaiba", Text: "kaiba~2"), result.Note);
        Assert.False(rec.Decks.ContainsKey("kaiba~2"));
        Assert.Single(rec.Decks);
    }

    [Theory]
    [InlineData("deck_name_invalid")]
    [InlineData("ydc_malformed")]
    [InlineData("ydc_header")]
    [InlineData("ydc_too_big")]
    [InlineData("ydc_unknown_card")]
    public void RefusedForGoodIsNotSentAgain(string error)
    {
        var rec = Character();
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "refused", error, message: "Plain words."));
        Assert.Equal("bb", rec.Refused["kaiba"]);
        Assert.Empty(rec.Held);
        Assert.Null(rec.Decks["kaiba"].Sent);
        Assert.Equal(new SyncNote(SyncNoteKind.Refused, "kaiba", Text: "Plain words."), result.Note);
    }

    [Theory]
    [InlineData("too_many_decks")]
    [InlineData("no_room")]
    [InlineData("something_new")]
    public void RefusedForNowIsHeld(string error)
    {
        var rec = Character();
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "refused", error));
        Assert.Equal("bb", rec.Held["kaiba"]);
        Assert.Empty(rec.Refused);
        Assert.NotNull(result.Note);
    }

    [Fact]
    public void ARateLimitIsNeitherRefusedNorHeld()
    {
        var rec = Character();
        var result = Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "refused", "rate_limited", retry: 30));
        Assert.Empty(rec.Refused);
        Assert.Empty(rec.Held);
        Assert.Null(result.Note);
        Assert.Equal((true, 30), (result.Limited, result.RetryAfter));
    }

    [Fact]
    public void ARefusedNewDeckLeavesNoRecordBehind()
    {
        var rec = Character();
        Outcomes.SetSent(rec, "joey", "cc");
        Assert.Equal("", rec.Decks["joey"].Version);
        Outcomes.Save(rec, "joey", "cc", Noon, Answer("save", "refused", "too_many_decks") with { Name = "joey" });
        Assert.False(rec.Decks.ContainsKey("joey"));
    }

    [Fact]
    public void DeletedAndGoneDropTheRecord()
    {
        foreach (string outcome in new[] { "deleted", "gone" })
        {
            var rec = Character();
            Assert.Equal(new Outcome(), Outcomes.Delete(rec, "kaiba", Answer("delete", outcome)));
            Assert.Empty(rec.Decks);
        }
    }

    [Fact]
    public void DeleteConflictRecreates()
    {
        var rec = Character();
        var result = Outcomes.Delete(rec, "kaiba", Answer("delete", "conflict", version: "101.4"));
        Assert.Equal(FileStep.Create, result.File);
        Assert.Empty(rec.Decks);
    }

    [Fact]
    public void ADeleteTheServerRefusedKeepsTheRecord()
    {
        var rec = Character();
        var result = Outcomes.Delete(rec, "kaiba", Answer("delete", "refused", "rate_limited", retry: 9));
        Assert.Equal((true, 9), (result.Limited, result.RetryAfter));
        Assert.Single(rec.Decks);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("conflict")]
    public void ActiveAnswerAdoptsTheServersDeck(string outcome)
    {
        var rec = Character();
        rec.RefusedActive = "joey|deck1";
        Outcomes.Active(rec, "joey", "joey", Answer("active", outcome, active: "jaden"));
        Assert.Equal(("jaden", "joey"), (rec.BaseActive, rec.ConfigSeen));
        Assert.Null(rec.RefusedActive);
    }

    [Fact]
    public void ActiveRefusedIsNotSentAgain()
    {
        var rec = Character();
        Outcomes.Active(rec, "joey", "joey", Answer("active", "refused", "deck_not_playable"));
        Assert.Equal(("joey|deck1", "joey", "deck1"), (rec.RefusedActive, rec.ConfigSeen, rec.BaseActive));
        Assert.Empty(rec.Held);
    }

    [Fact]
    public void ActiveDeckNotFoundIsHeldForThePlayPass()
    {
        var rec = Character();
        Outcomes.Active(rec, "joey", "joey", Answer("active", "refused", "deck_not_found"));
        Assert.Null(rec.RefusedActive);
        Assert.Equal("joey|deck1", rec.Held[Outcomes.ActiveKey]);
        Assert.Equal("deck1", rec.ConfigSeen);
    }

    [Fact]
    public void NoCharacterDropsTheRecord()
    {
        var rec = Character();
        Assert.True(Outcomes.Save(rec, "kaiba", "bb", Noon, Answer("save", "refused", "no_character")).Forgotten);
        Assert.True(Outcomes.Delete(rec, "kaiba", Answer("delete", "refused", "no_character")).Forgotten);
        Assert.True(Outcomes.Active(rec, "kaiba", "kaiba", Answer("active", "refused", "no_character")).Forgotten);
    }

    [Fact]
    public void SettingTheSentMarkerKeepsTheRecordedVersion()
    {
        var rec = Character();
        Outcomes.SetSent(rec, "kaiba", "cc");
        Assert.Equal(("101.1", "aa", "cc"), (rec.Decks["kaiba"].Version, rec.Decks["kaiba"].Hash, rec.Decks["kaiba"].Sent));
        Outcomes.SetSent(rec, "kaiba", null);
        Assert.Null(rec.Decks["kaiba"].Sent);
        Assert.Equal("101.1", rec.Decks["kaiba"].Version);
    }
}
