using Chaos.Sync;

namespace Chaos.Tests;

public sealed class DeckPlanTests
{
    static readonly DateTimeOffset Noon = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    static DeckRecord Kept(string version = "1.1", string hash = "aa", DateTimeOffset? mtime = null, string? ack = null) =>
        new() { Version = version, Hash = hash, Mtime = mtime ?? Noon, Ack = ack };

    static DeckFacts Deck(string? local = null, DeckRecord? record = null, string? server = null, bool unreadable = false,
                          string? refused = null, string? held = null, DateTimeOffset? mtime = null, Erased erased = Erased.Yes,
                          bool mayDelete = true) =>
        new("kaiba", local, local is null ? null : mtime ?? Noon, unreadable, record, refused, held, server, erased, mayDelete);

    static IReadOnlyList<DeckAction> Idle(DeckFacts deck, bool play = true) =>
        DeckPlan.Make([deck, Other("a"), Other("b")], play).Actions.Where(action => action.Name == "kaiba").ToList();

    static DeckFacts Other(string name) => new(name, "ff", Noon, false, Kept(hash: "ff"), null, null, "1.1");

    static DeckAction? Only(DeckFacts deck, bool play = true) => Idle(deck, play).SingleOrDefault();

    public static TheoryData<int, DeckStep?, string?, string?> Rows => new()
    {
        { 1, null, null, null },
        { 2, DeckStep.Create, null, null },
        { 3, DeckStep.Save, null, null },
        { 4, DeckStep.Save, null, null },
        { 5, null, null, null },
        { 6, DeckStep.Overwrite, null, "aa" },
        { 7, DeckStep.Remove, null, "aa" },
        { 8, DeckStep.Save, "1.1", null },
        { 9, DeckStep.Save, "1.1", null },
        { 10, DeckStep.Save, "1.1", null },
        { 11, DeckStep.Delete, "1.1", null },
        { 12, DeckStep.Create, null, null },
        { 13, DeckStep.Drop, null, null },
        { 14, null, null, null },
        { 15, DeckStep.Counted, null, null },
        { 16, DeckStep.Save, null, null },
        { 17, DeckStep.Save, null, null },
        { 18, DeckStep.Create, null, null },
    };

    static DeckFacts RowFacts(int row) => row switch
    {
        1 => Deck(),
        2 => Deck(server: "1.1"),
        3 => Deck("bb"),
        4 => Deck("bb", server: "1.1"),
        5 => Deck("aa", Kept(), "1.1"),
        6 => Deck("aa", Kept(), "1.2"),
        7 => Deck("aa", Kept()),
        8 => Deck("bb", Kept(), "1.1"),
        9 => Deck("bb", Kept(), "1.2"),
        10 => Deck("bb", Kept()),
        11 => Deck(record: Kept(), server: "1.1"),
        12 => Deck(record: Kept(), server: "1.2"),
        13 => Deck(record: Kept()),
        14 => Deck(null, Kept(), "1.1", unreadable: true),
        15 => Deck("bb", Kept(), "1.1", refused: "bb"),
        16 => Deck("aa", Kept("1.5"), "1.2"),
        17 => Deck("bb", Kept("1.5"), "1.2"),
        _ => Deck(record: Kept("1.5"), server: "1.2"),
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void RowsOfTheTable(int row, DeckStep? step, string? @base, string? expected)
    {
        var action = Only(RowFacts(row));
        Assert.Equal(step, action?.Step);
        Assert.Equal(@base, action?.Base);
        Assert.Equal(expected, action?.Expected);
    }

    [Fact]
    public void NeighbouringRowsDoNotGiveEachOthersAnswer()
    {
        Assert.NotEqual(Only(RowFacts(6)), Only(RowFacts(5)));
        Assert.NotEqual(Only(RowFacts(7)), Only(RowFacts(6)));
        Assert.NotEqual(Only(RowFacts(12)), Only(RowFacts(11)));
        Assert.NotEqual(Only(RowFacts(13)), Only(RowFacts(12)));
        Assert.NotEqual(Only(RowFacts(16)), Only(RowFacts(5)));
        Assert.NotEqual(Only(RowFacts(18)), Only(RowFacts(13)));
    }

    [Fact]
    public void UnreadableNeverPlansAWrite()
    {
        foreach (string? server in new string?[] { null, "1.1", "1.2", "1.0" })
            Assert.Null(Only(Deck(null, Kept(), server, unreadable: true)));
    }

    [Fact]
    public void AckHashCountsAsUnchanged()
    {
        Assert.Null(Only(Deck("cc", Kept(ack: "cc"), "1.1")));
        Assert.Equal(DeckStep.Overwrite, Only(Deck("cc", Kept(ack: "cc"), "1.2"))!.Step);
        Assert.Equal(DeckStep.Save, Only(Deck("dd", Kept(ack: "cc"), "1.1"))!.Step);
    }

    [Fact]
    public void RefusedHashNotSentAgain()
    {
        Assert.Equal(DeckStep.Counted, Only(Deck("bb", refused: "bb"))!.Step);
        Assert.Equal(DeckStep.Save, Only(Deck("cc", refused: "bb"))!.Step);
    }

    [Fact]
    public void HeldOnlyAtPlay()
    {
        var held = Deck("bb", Kept(), "1.1", held: "bb");
        Assert.Equal(DeckStep.Counted, Only(held, play: false)!.Step);
        Assert.Equal(DeckStep.Save, Only(held, play: true)!.Step);
    }

    [Fact]
    public void FileOlderThanRecordedTimePushesWithNullBase()
    {
        Assert.Null(Only(Deck("bb", Kept(), "1.1", mtime: Noon - TimeSpan.FromHours(1)))!.Base);
        Assert.Equal("1.1", Only(Deck("bb", Kept(), "1.1", mtime: Noon))!.Base);
        Assert.Equal("1.1", Only(Deck("bb", Kept(), "1.1", mtime: Noon + TimeSpan.FromHours(1)))!.Base);
    }

    [Fact]
    public void RecordWithNoTimeNeverCountsAsOlder()
    {
        var kept = Kept();
        kept.Mtime = null;
        Assert.Equal("1.1", Only(Deck("bb", kept, "1.1", mtime: Noon - TimeSpan.FromDays(9)))!.Base);
    }

    [Fact]
    public void BehindVersionIsAConflictNotAnOverwrite()
    {
        foreach (string server in new[] { "1.2", "1.4", "0.9" })
        {
            var action = Only(Deck("aa", Kept("1.5"), server))!;
            Assert.Equal((DeckStep.Save, null), (action.Step, action.Base));
        }
    }

    [Fact]
    public void LowerBornIsBehind()
    {
        Assert.True(DeckPlan.Behind("100.9", "101.1"));
        Assert.True(DeckPlan.Behind("101.1", "101.2"));
        Assert.False(DeckPlan.Behind("101.2", "101.2"));
        Assert.False(DeckPlan.Behind("102.1", "101.9"));
        Assert.False(DeckPlan.Behind("x", "101.9"));
        Assert.False(DeckPlan.Behind("101.9", ""));
    }

    [Fact]
    public void SameDeckAtASeparateCaseIsOneDeck()
    {
        var plan = DeckPlan.Make([Deck("aa", Kept(), "1.1") with { Name = "Kaiba" }], true);
        Assert.Empty(plan.Actions);
    }

    [Fact]
    public void AnUnchangedDeckTheServerDeletedIsRemovedHere()
    {
        var action = Assert.Single(Idle(Deck("aa", Kept())));
        Assert.Equal((DeckStep.Remove, "aa"), (action.Step, action.Expected));
    }

    [Fact]
    public void AnUnchangedDeckThatIsGoneWithoutADeleteIsSentUpAsNew()
    {
        var action = Assert.Single(Idle(Deck("aa", Kept(), erased: Erased.No)));
        Assert.Equal((DeckStep.Save, null), (action.Step, action.Base));
    }

    [Fact]
    public void AnUnchangedDeckIsLeftAloneWhenTheServerSaidNothingOfDeletes()
    {
        Assert.Empty(Idle(Deck("aa", Kept(), erased: Erased.Unknown)));
    }

    [Fact]
    public void AChangedDeckTheServerLostIsSentWhateverTheDeletesSay()
    {
        foreach (var erased in Enum.GetValues<Erased>())
            Assert.Equal(("1.1", DeckStep.Save), (Only(Deck("bb", Kept(), erased: erased))!.Base, Only(Deck("bb", Kept(), erased: erased))!.Step));
    }

    [Fact]
    public void AMissingDeckIsDeletedThereOnlyWhenItMay()
    {
        Assert.Equal(DeckStep.Delete, Only(Deck(record: Kept(), server: "1.1", mayDelete: true))!.Step);
        Assert.Equal(DeckStep.Create, Only(Deck(record: Kept(), server: "1.1", mayDelete: false))!.Step);
    }

    [Fact]
    public void AMissingDeckTheServerChangedComesBackWhateverTheRule()
    {
        Assert.Equal(DeckStep.Create, Only(Deck(record: Kept(), server: "1.2", mayDelete: true))!.Step);
        Assert.Equal(DeckStep.Create, Only(Deck(record: Kept(), server: "1.2", mayDelete: false))!.Step);
    }

    [Fact]
    public void ManyDecksAreHandledOneByOneWithoutQuestions()
    {
        var decks = new List<DeckFacts>();
        for (int n = 0; n < 3; n++)
            decks.Add(new DeckFacts("g" + n, "aa", Noon, false, Kept(), null, null, null, Erased.Yes));
        for (int n = 0; n < 3; n++)
            decks.Add(new DeckFacts("m" + n, null, null, false, Kept(), null, null, "1.1"));
        var steps = DeckPlan.Make(decks, true).Actions.Select(action => action.Step).ToList();
        Assert.Equal(3, steps.Count(step => step == DeckStep.Remove));
        Assert.Equal(3, steps.Count(step => step == DeckStep.Delete));
    }

    [Fact]
    public void ABornIsReadFromAVersion()
    {
        Assert.Equal(101, DeckPlan.Born("101.7"));
        Assert.Null(DeckPlan.Born("x"));
        Assert.Null(DeckPlan.Born(""));
    }

    [Fact]
    public void ActiveChangeFollowsTheFileNotTheServer()
    {
        Assert.Null(DeckPlan.ActiveChange(true, "kaiba", "kaiba", "joey", null));
        Assert.Equal("joey", DeckPlan.ActiveChange(true, "joey", "kaiba", "kaiba", null));
        Assert.Null(DeckPlan.ActiveChange(false, "joey", null, null, null));
        Assert.Null(DeckPlan.ActiveChange(true, "JOEY", "joey", "kaiba", null));
        Assert.Equal("joey", DeckPlan.ActiveChange(true, "joey", null, null, null));
        Assert.Null(DeckPlan.ActiveChange(true, "joey", "kaiba", "kaiba", "joey|kaiba"));
        Assert.Null(DeckPlan.ActiveChange(true, "a deck", "kaiba", "kaiba", null));
        Assert.Null(DeckPlan.ActiveChange(true, null, "kaiba", "kaiba", null));
    }
}
