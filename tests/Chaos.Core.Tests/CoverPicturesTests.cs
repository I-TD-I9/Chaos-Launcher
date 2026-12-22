using System.Net;
using System.Text;
using System.Text.Json;
using Chaos.Game;
using Chaos.Pictures;
using Chaos.Titles;
using static Chaos.Tests.CardPicturesTests;

namespace Chaos.Tests;

public sealed class CoverPicturesTests : IDisposable
{
    static readonly Uri Api = new("https://api.example.test/");
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-covers-" + Guid.NewGuid().ToString("N"));
    readonly FakeServer server = new();
    readonly ManualClock clock = new();
    readonly List<TimeSpan> pauses = [];

    string Bc => Path.Combine(root, "bc");
    string Staging => Bc + ".covers.partial";
    string CardStaging => Bc + ".partial";
    string Outside => Path.Combine(root, "outside");

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    const string Folder = "data/y/online/result/";
    const string ListFile = Folder + "selectpack.txt";
    const string Cover = Folder + "p07-1-b31.bmp";
    const string Other = Folder + "ptm-1-a01.bmp";

    static byte[] Picture(int seed, int length) => [0x42, 0x4D, .. Enumerable.Range(0, length).Select(i => (byte)(i * seed))];

    // Stands in for the game's own list: a comment and 41 names.
    static readonly byte[] StockList = Encoding.ASCII.GetBytes(
        "// layout\r\n" + string.Concat(Enumerable.Range(0, 41).Select(i => $"stock{i}.bmp\r\n")));

    // The game's own part of it: the comment and four names.
    static readonly int StockSize = Encoding.ASCII.GetByteCount("// layout\r\n") + 4 * Encoding.ASCII.GetByteCount("stock0.bmp\r\n");

    static readonly CoverStock Stock = new(StockSize, Sha(StockList[..StockSize]));

    // A pack of covers.
    static readonly Dictionary<string, byte[]> Pack = new()
    {
        [ListFile] = [.. StockList, .. Encoding.ASCII.GetBytes("p07-1-b31.bmp\r\nptm-1-a01.bmp\r\n")],
        [Cover] = Picture(7, 3000),
        [Other] = Picture(11, 3000),
    };

    static readonly byte[] OldList = Encoding.ASCII.GetBytes("// layout\r\nP05-1-F1.bmp\r\n");

    // Card pictures, to run beside them.
    static readonly Dictionary<string, byte[]> Cards = new()
    {
        ["data/card/list_card.txt"] = Encoding.ASCII.GetBytes("// slot 0\r\ncard_ura.bmp\r\n"),
        ["data/card/bc1441.jpg"] = [0xFF, 0xD8, 0xFF, .. Enumerable.Range(0, 300).Select(i => (byte)(i * 5)), 0xFF, 0xD9],
    };

    static string Manifest(Dictionary<string, byte[]> pack) => JsonSerializer.Serialize(new
    {
        format = 1,
        client = "Ver.060110.00",
        files = pack.OrderBy(file => file.Key, StringComparer.Ordinal)
                    .Select(file => new { path = file.Key, sha256 = Sha(file.Value), size = file.Value.Length }),
    });

    void Serve(string manifestPath, Dictionary<string, byte[]> pack)
    {
        server.Routes[manifestPath] = () => Ok(Encoding.UTF8.GetBytes(Manifest(pack)), "application/json");
        foreach (var (path, content) in pack)
            server.Routes["/art/files/" + Stored(path, content)] = () => Ok(content);
    }

    void ServeCovers(Dictionary<string, byte[]>? pack = null) => Serve("/art/covers.json", pack ?? Pack);

    void ServeCards() => Serve("/art/manifest.json", Cards);

    static string Route(string path, byte[] content) => "/art/files/" + Stored(path, content);

    async Task<PicturesOutcome> Update(PictureUpdater updater, List<PicturesProgress>? steps = null)
    {
        var update = updater.UpdateAsync(Bc, steps is null ? null : new Steps(steps));
        while (!update.IsCompleted)
        {
            if (clock.NextDue(TimeSpan.FromSeconds(5)) is { } pause)
            {
                pauses.Add(pause);
                clock.Advance(pause);
            }
            else
            {
                await Task.WhenAny(update, Task.Delay(5));
            }
        }
        return await update;
    }

    CoverPictures Covers() => new(new HttpClient(server), Api, clock, Stock);

    CardPictures CardPics() => new(new HttpClient(server), Api, clock);

    Task<PicturesOutcome> UpdateCovers(List<PicturesProgress>? steps = null) => Update(Covers(), steps);

    Task<PicturesOutcome> UpdateCards() => Update(CardPics());

    sealed class Steps(List<PicturesProgress> steps) : IProgress<PicturesProgress>
    {
        public void Report(PicturesProgress value)
        {
            lock (steps)
                steps.Add(value);
        }
    }

    Dictionary<string, byte[]> ReadBc() =>
        !Directory.Exists(Bc) ? new Dictionary<string, byte[]>()
        : Directory.GetFiles(Bc, "*", SearchOption.AllDirectories)
                   .ToDictionary(file => Path.GetRelativePath(Bc, file).Replace('\\', '/'), File.ReadAllBytes);

    static void AssertSame(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (path, content) in expected)
            Assert.Equal(content, actual[path]);
    }

    static Dictionary<string, byte[]> Union(params Dictionary<string, byte[]>[] packs) =>
        packs.SelectMany(pack => pack).ToDictionary(file => file.Key, file => file.Value);

    void Put(string path, byte[] content)
    {
        string file = Path.Combine(Bc, path.Replace('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
    }

    string At(string path) => Path.Combine(Bc, path.Replace('/', '\\'));

    // An older set of covers, with its list.
    void PutOldSet()
    {
        Put(ListFile, OldList);
        Put(Cover, [1, 2, 3]);
    }

    // The player's other files in bc.
    Dictionary<string, byte[]> PutOthers()
    {
        var others = new Dictionary<string, byte[]>(Cards) { [TitleNames.FileName] = [1, 2, 3] };
        foreach (var entry in CardTexts.Entries)
            others[entry.Replace('\\', '/')] = [4, 5, 6];
        foreach (var (path, content) in others)
            Put(path, content);
        return others;
    }

    [Fact]
    public async Task FetchesMissingCovers()
    {
        ServeCovers();
        var steps = new List<PicturesProgress>();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers(steps));
        AssertSame(Pack, ReadBc());
        Assert.False(Directory.Exists(Staging));
        Assert.Equal(new PicturesProgress(0, 0), steps[0]);
        Assert.Equal(new PicturesProgress(0, 3), steps[1]);
        Assert.Equal([1, 2, 3], steps.Skip(2).Select(step => step.Done).Order());
        Assert.Equal(4, server.Asked.Count);
        Assert.Equal("/art/covers.json", server.Asked[0]);
        Assert.DoesNotContain("/art/manifest.json", server.Asked);
        Assert.Empty(pauses);
    }

    [Fact]
    public async Task KeepsExistingCovers()
    {
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        var written = File.GetLastWriteTimeUtc(At(Cover)).AddHours(-1);
        File.SetLastWriteTimeUtc(At(Cover), written);
        server.Forget();

        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        Assert.Equal(["/art/covers.json"], server.Asked);
        Assert.Equal(written, File.GetLastWriteTimeUtc(At(Cover)));
        AssertSame(Pack, ReadBc());
    }

    [Fact]
    public async Task RefetchesChangedCover()
    {
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        // Same size, then a different size.
        var changed = (byte[])Pack[Other].Clone();
        changed[10] ^= 0xFF;
        Put(Other, changed);
        server.Forget();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        Assert.Equal(["/art/covers.json", Route(Other, Pack[Other])], server.Asked);
        Put(Cover, [1, 2, 3]);
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
    }

    // The list names pictures, so it goes in after them.
    [Fact]
    public async Task ListGoesInLast()
    {
        PutOldSet();
        ServeCovers();
        // Like a program holding the picture open.
        using (new FileStream(At(Cover), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(PicturesOutcome.Unwritable, await UpdateCovers());
        Assert.Equal(OldList, File.ReadAllBytes(At(ListFile)));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(At(Cover)));

        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
    }

    // A picture the list names is never deleted before its new copy is made.
    [Fact]
    public async Task ChangedCoverIsNeverLeftMissingByAFailedCopy()
    {
        PutOldSet();
        ServeCovers();
        // The copy can't be made: its partial name is taken by a folder.
        Directory.CreateDirectory(At(Cover) + ".new");
        Assert.Equal(PicturesOutcome.Unwritable, await UpdateCovers());
        Assert.Equal([1, 2, 3], File.ReadAllBytes(At(Cover)));
        Assert.Equal(OldList, File.ReadAllBytes(At(ListFile)));

        Directory.Delete(At(Cover) + ".new");
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.False(File.Exists(At(Cover) + ".new"));
    }

    [Fact]
    public async Task LockedListKeepsOldList()
    {
        PutOldSet();
        ServeCovers();
        using (new FileStream(At(ListFile), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(PicturesOutcome.Unwritable, await UpdateCovers());
        Assert.Equal(OldList, File.ReadAllBytes(At(ListFile)));
        Assert.False(File.Exists(At(ListFile) + ".new"));

        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
    }

    // The list is swapped in, so a link to it is replaced, never written through.
    [Fact]
    public async Task ReplacesLinkedList()
    {
        string document = Path.Combine(Outside, "document.txt");
        string spare = Path.Combine(Outside, "spare.txt");
        Directory.CreateDirectory(Outside);
        File.WriteAllText(document, "the player's own document");
        File.WriteAllText(spare, "another one");
        Directory.CreateDirectory(Path.GetDirectoryName(At(ListFile))!);
        CardPicturesTests.Link("/H", At(ListFile), document);
        CardPicturesTests.Link("/H", At(ListFile) + ".new", spare);
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.Equal("the player's own document", File.ReadAllText(document));
        Assert.Equal("another one", File.ReadAllText(spare));
    }

    [Fact]
    public async Task RemovesUnlistedCovers()
    {
        Put(Folder + "old.bmp", [1]);
        Put(Folder + "sub/x.bmp", [2]);
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.False(Directory.Exists(At(Folder + "sub")));
    }

    // Only the cover folder is the updater's.
    [Fact]
    public async Task LeavesOtherFilesAlone()
    {
        var others = PutOthers();
        others["data/y/online/other.txt"] = [7];
        others["data/y/duel/card.bmp"] = [8];
        others["Voice/BGM01/b_water.wav"] = [9];
        foreach (var path in new[] { "data/y/online/other.txt", "data/y/duel/card.bmp", "Voice/BGM01/b_water.wav" })
            Put(path, others[path]);
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Union(Pack, others), ReadBc());
    }

    [Fact]
    public async Task NotFoundClearsOnlyCovers()
    {
        var others = PutOthers();
        PutOldSet();
        Put(Folder + "sub/x.bmp", [2]);
        Directory.CreateDirectory(Staging);
        File.WriteAllBytes(Path.Combine(Staging, "left.bmp"), [1]);
        Directory.CreateDirectory(CardStaging);
        File.WriteAllBytes(Path.Combine(CardStaging, "left.jpg"), [1]);
        // The covers manifest is a 404: the game's own covers.
        Assert.Equal(PicturesOutcome.None, await UpdateCovers());
        AssertSame(others, ReadBc());
        Assert.False(Directory.Exists(At("data/y")));
        Assert.False(Directory.Exists(Staging));
        Assert.True(File.Exists(Path.Combine(CardStaging, "left.jpg")));
    }

    [Fact]
    public async Task NotFoundKeepsOtherFilesInTree()
    {
        PutOldSet();
        Put("data/y/duel/card.bmp", [8]);
        Assert.Equal(PicturesOutcome.None, await UpdateCovers());
        AssertSame(new Dictionary<string, byte[]> { ["data/y/duel/card.bmp"] = [8] }, ReadBc());
    }

    // A stop partway through leaves no list rather than one for missing pictures.
    [Fact]
    public async Task ClearRemovesListFirst()
    {
        PutOldSet();
        Put(Other, [4]);
        using (new FileStream(At(Other), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(PicturesOutcome.Unwritable, await UpdateCovers());
        Assert.False(File.Exists(At(ListFile)));
    }

    [Fact]
    public async Task NotFoundWithNoBcIsNothing()
    {
        Assert.Equal(PicturesOutcome.None, await UpdateCovers());
        Assert.False(Directory.Exists(Bc));
    }

    // Card updates leave the covers where they are.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardUpdateKeepsCovers(bool pictures)
    {
        PutOldSet();
        Put(Folder + "unlisted.bmp", [5]);
        Put("data/card/bc9999.jpg", [1]);
        if (pictures)
            ServeCards();
        Assert.Equal(pictures ? PicturesOutcome.UpToDate : PicturesOutcome.None, await UpdateCards());
        var expected = new Dictionary<string, byte[]>
        {
            [ListFile] = OldList,
            [Cover] = [1, 2, 3],
            [Folder + "unlisted.bmp"] = [5],
        };
        AssertSame(pictures ? Union(Cards, expected) : expected, ReadBc());
    }

    // Covers updates leave the cards, the titles and the card names where they are.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoverUpdateKeepsCardFiles(bool covers)
    {
        var others = PutOthers();
        Put("data/card/bc9999.jpg", [1]);
        Put("data/mini/bc9999.jpg", [1]);
        others["data/card/bc9999.jpg"] = [1];
        others["data/mini/bc9999.jpg"] = [1];
        Directory.CreateDirectory(CardStaging);
        File.WriteAllBytes(Path.Combine(CardStaging, "left.jpg"), [1]);
        if (covers)
            ServeCovers();
        Assert.Equal(covers ? PicturesOutcome.UpToDate : PicturesOutcome.None, await UpdateCovers());
        AssertSame(covers ? Union(Pack, others) : others, ReadBc());
        Assert.True(File.Exists(Path.Combine(CardStaging, "left.jpg")));
    }

    [Fact]
    public async Task BothUpdatersShareBc()
    {
        var others = PutOthers();
        ServeCards();
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCards());
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Union(Pack, others), ReadBc());
        // Again, in the other order, with nothing to fetch.
        server.Forget();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCards());
        AssertSame(Union(Pack, others), ReadBc());
        Assert.Equal(["/art/covers.json", "/art/manifest.json"], server.Asked);
        Assert.False(Directory.Exists(Staging));
        Assert.False(Directory.Exists(CardStaging));
    }

    // Half-fetched files of one set are not the other's to delete.
    [Fact]
    public async Task StagingFoldersAreApart()
    {
        ServeCovers();
        ServeCards();
        Directory.CreateDirectory(CardStaging);
        File.WriteAllBytes(Path.Combine(CardStaging, "left.jpg"), [1]);
        Directory.CreateDirectory(Staging);
        File.WriteAllBytes(Path.Combine(Staging, "left.bmp"), [1]);
        server.Routes.Remove(Route("data/card/bc1441.jpg", Cards["data/card/bc1441.jpg"]));
        Assert.Equal(PicturesOutcome.Refused, await UpdateCards());
        Assert.True(File.Exists(Path.Combine(Staging, "left.bmp")));
        server.Routes.Remove(Route(Cover, Pack[Cover]));
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        Assert.True(File.Exists(Path.Combine(CardStaging, "left.jpg")));
    }

    [Theory]
    [InlineData("altered")]
    [InlineData("longer")]
    [InlineData("shorter")]
    public async Task RejectsBadFile(string how)
    {
        PutOldSet();
        var before = ReadBc();
        ServeCovers();
        byte[] good = Pack[Cover];
        byte[] bad = how switch
        {
            "altered" => [.. good[..^1], 0x00],
            "longer" => [.. good, 0x00],
            _ => good[..^1],
        };
        string route = Route(Cover, good);
        server.Routes[route] = () => Ok(bad);
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
        Assert.Single(server.Asked, route);
    }

    [Theory]
    [InlineData("few")]
    [InlineData("many")]
    [InlineData("prefix")]
    public async Task RejectsUnsuitableList(string how)
    {
        PutOldSet();
        var before = ReadBc();
        byte[] names(int count) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, count).Select(i => $"extra{i}.bmp\r\n")));
        byte[] list = how switch
        {
            "few" => StockList[..^Encoding.ASCII.GetByteCount("stock40.bmp\r\n")],
            "many" => [.. StockList, .. names(263 - 41 + 1)],
            _ => [(byte)'X', .. StockList[1..], .. names(2)],
        };
        ServeCovers(new Dictionary<string, byte[]>(Pack) { [ListFile] = list });
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
    }

    [Fact]
    public async Task AcceptsEdgeLineCounts()
    {
        byte[] names(int count) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, count).Select(i => $"extra{i}.bmp\r\n")));
        ServeCovers(new Dictionary<string, byte[]>(Pack) { [ListFile] = [.. StockList, .. names(263 - 41)] });
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
    }

    [Fact]
    public async Task RejectsMissingFile()
    {
        PutOldSet();
        var before = ReadBc();
        ServeCovers();
        server.Routes.Remove(Route(Other, Pack[Other]));
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
    }

    [Fact]
    public async Task OfflineKeepsCovers()
    {
        PutOldSet();
        var before = ReadBc();
        server.Routes["/art/covers.json"] = () => throw new HttpRequestException("no route to host");
        Assert.Equal(PicturesOutcome.Unreachable, await UpdateCovers());
        AssertSame(before, ReadBc());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ServerErrorKeepsCovers(HttpStatusCode status)
    {
        PutOldSet();
        var before = ReadBc();
        server.Routes["/art/covers.json"] = () => new HttpResponseMessage(status) { Content = new StringContent("<html>busy</html>") };
        Assert.Equal(PicturesOutcome.Unreachable, await UpdateCovers());
        AssertSame(before, ReadBc());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task RetriesFailedFile(HttpStatusCode? status)
    {
        ServeCovers();
        string route = Route(Other, Pack[Other]);
        var answer = server.Routes[route];
        int tries = 0;
        server.Routes[route] = () => ++tries > 2 ? answer()
            : status is { } refusal ? new HttpResponseMessage(refusal) : throw new HttpRequestException("connection reset");
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.Equal(3, server.Asked.Count(path => path == route));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], pauses);
    }

    // The old set stays whole until the new one is complete.
    [Fact]
    public async Task ResumesAfterNetworkFailure()
    {
        PutOldSet();
        var before = ReadBc();
        ServeCovers();
        string route = Route(Other, Pack[Other]);
        var answer = server.Routes[route];
        server.Routes[route] = () => throw new HttpRequestException("connection reset");
        Assert.Equal(PicturesOutcome.Unreachable, await UpdateCovers());
        AssertSame(before, ReadBc());
        Assert.Equal(3, server.Asked.Count(path => path == route));

        // Finished files stay staged and aren't refetched.
        var kept = Directory.Exists(Staging) ? Directory.GetFiles(Staging, "*.*").Select(Path.GetFileName).ToList() : [];
        server.Routes[route] = answer;
        server.Forget();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.All(kept, name => Assert.DoesNotContain("/art/files/" + name, server.Asked));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task TimeoutKeepsOldCovers()
    {
        PutOldSet();
        var before = ReadBc();
        ServeCovers();
        string route = Route(Other, Pack[Other]);
        using var blocked = new SemaphoreSlim(0);
        server.Waits[route] = async cancel =>
        {
            blocked.Release();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        var update = Covers().UpdateAsync(Bc);
        Assert.True(await blocked.WaitAsync(TimeSpan.FromSeconds(10)));
        string[] others = [Stored(ListFile, Pack[ListFile]), Stored(Cover, Pack[Cover])];
        await WaitUntil(() => others.All(name => File.Exists(Path.Combine(Staging, name))));
        clock.Advance(TimeSpan.FromSeconds(60));
        await WaitUntil(() => clock.NextDue(TimeSpan.FromSeconds(5)) is not null);
        Assert.Equal(TimeSpan.FromSeconds(1), clock.NextDue(TimeSpan.FromSeconds(5)));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await blocked.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(update.IsCompleted);
        clock.Advance(PictureUpdater.TimeLimit - TimeSpan.FromSeconds(61));

        Assert.Equal(PicturesOutcome.Unfinished, await update);
        AssertSame(before, ReadBc());
        Assert.All(others, name => Assert.True(File.Exists(Path.Combine(Staging, name)), name));

        server.Waits.Remove(route);
        server.Forget();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Pack, ReadBc());
        Assert.Equal(["/art/covers.json", route], server.Asked);
    }

    // Waits in real time for other threads.
    static async Task WaitUntil(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "timed out");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task WaitsAMinuteForServer()
    {
        PutOldSet();
        var before = ReadBc();
        ServeCovers();
        using var blocked = new SemaphoreSlim(0);
        server.Waits["/art/covers.json"] = async cancel =>
        {
            blocked.Release();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        var update = Covers().UpdateAsync(Bc);
        Assert.True(await blocked.WaitAsync(TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(50);
        Assert.False(update.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PicturesOutcome.Unreachable, await update);
        AssertSame(before, ReadBc());
    }

    // Only a 404 says the server has no covers.
    [Theory]
    [InlineData("<html><body>Sign in to the Wi-Fi</body></html>")]
    [InlineData("""{"format": 1, "client": "Ver.060110.00", "files": [{"path": "data/y/online/result/selectpack.txt", "sha256": "00""")]
    [InlineData("""{"ok": true}""")]
    [InlineData("""{"format": 2, "files": []}""")]
    // No list.
    [InlineData("""{"format": 1, "files": []}""")]
    public async Task BadReplyKeepsCovers(string reply)
    {
        PutOldSet();
        var before = ReadBc();
        server.Routes["/art/covers.json"] = () => Ok(Encoding.UTF8.GetBytes(reply), "text/html");
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
    }

    [Fact]
    public async Task CardManifestIsRefused()
    {
        PutOldSet();
        var before = ReadBc();
        server.Routes["/art/covers.json"] = () => Ok(Encoding.UTF8.GetBytes(Manifest(Cards)), "application/json");
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
        Assert.Equal(["/art/covers.json"], server.Asked);
    }

    [Fact]
    public async Task RejectsLargeManifest()
    {
        server.Routes["/art/covers.json"] = () => Ok(new byte[2 * 1024 * 1024 + 1], "application/json");
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
    }

    [Fact]
    public async Task RemovesLinkButNotTarget()
    {
        Directory.CreateDirectory(Outside);
        File.WriteAllBytes(Path.Combine(Outside, "keep.bmp"), [7]);
        // Even with the listed file inside.
        File.WriteAllBytes(Path.Combine(Outside, "p07-1-b31.bmp"), Pack[Cover]);
        Directory.CreateDirectory(At("data/y/online"));
        CardPicturesTests.Link("/J", At(Folder.TrimEnd('/')), Outside);
        ServeCovers();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        Assert.False(new DirectoryInfo(At(Folder.TrimEnd('/'))).Attributes.HasFlag(FileAttributes.ReparsePoint));
        AssertSame(Pack, ReadBc());
        Assert.Equal(["keep.bmp", "p07-1-b31.bmp"], Directory.GetFiles(Outside).Select(Path.GetFileName).Order());
        Assert.Equal([7], File.ReadAllBytes(Path.Combine(Outside, "keep.bmp")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesBcLink(bool covers)
    {
        Directory.CreateDirectory(Path.Combine(Outside, "data", "y", "online", "result"));
        File.WriteAllBytes(Path.Combine(Outside, "data", "y", "online", "result", "keep.bmp"), [7]);
        Directory.CreateDirectory(root);
        CardPicturesTests.Link("/J", Bc, Outside);
        if (covers)
            ServeCovers();
        Assert.Equal(covers ? PicturesOutcome.UpToDate : PicturesOutcome.None, await UpdateCovers());
        Assert.False(Directory.Exists(Bc) && new DirectoryInfo(Bc).Attributes.HasFlag(FileAttributes.ReparsePoint));
        AssertSame(covers ? Pack : new Dictionary<string, byte[]>(), ReadBc());
        Assert.Equal([Path.Combine(Outside, "data", "y", "online", "result", "keep.bmp")],
                     Directory.GetFiles(Outside, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void PruneSkipsOneFolder()
    {
        Put("data/y/a.bmp", [1]);
        Put("data/card/a.jpg", [2]);
        Put("readme.txt", [3]);
        PictureUpdater.Prune(new DirectoryInfo(Bc), [], Path.GetFullPath(At("data/y")));
        AssertSame(new Dictionary<string, byte[]> { ["data/y/a.bmp"] = [1] }, ReadBc());
    }

    [Fact]
    public void ReportsTheWorstOutcome()
    {
        Assert.Equal(PicturesOutcome.UpToDate, PictureUpdater.Worse(PicturesOutcome.None, PicturesOutcome.UpToDate));
        Assert.Equal(PicturesOutcome.UpToDate, PictureUpdater.Worse(PicturesOutcome.UpToDate, PicturesOutcome.None));
        Assert.Equal(PicturesOutcome.Unreachable, PictureUpdater.Worse(PicturesOutcome.UpToDate, PicturesOutcome.Unreachable));
        Assert.Equal(PicturesOutcome.Unfinished, PictureUpdater.Worse(PicturesOutcome.Unfinished, PicturesOutcome.Refused));
        Assert.Equal(PicturesOutcome.Unwritable, PictureUpdater.Worse(PicturesOutcome.Unreachable, PicturesOutcome.Unwritable));
        Assert.Equal(PicturesOutcome.Unwritable, PictureUpdater.Worse(PicturesOutcome.Unwritable, PicturesOutcome.Unfinished));
    }

    // The gift banner: six files of one picture, in the cover folder.
    static readonly byte[] BannerFile = TestBanner.Make();

    static Dictionary<string, byte[]> WithBanner(Dictionary<string, byte[]>? pack = null, byte[]? file = null)
    {
        var set = new Dictionary<string, byte[]>(pack ?? Pack);
        foreach (string path in TestBanner.Paths)
            set[path] = file ?? BannerFile;
        return set;
    }

    string ResultFolder => CoverPictures.Result(Bc);

    [Fact]
    public async Task FetchesTheBanner()
    {
        var set = WithBanner();
        ServeCovers(set);
        var covers = Covers();
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        AssertSame(set, ReadBc());
        Assert.True(BannerCheck.InPlace(ResultFolder, covers.Applied));
        // Six names, one picture, one download.
        Assert.Single(server.Asked, Route(TestBanner.Paths[0], BannerFile));
    }

    [Fact]
    public async Task RefusesBannerWithAWrongHeader()
    {
        PutOldSet();
        var before = ReadBc();
        foreach (var (name, at, width, value) in TestBanner.Fields)
        {
            var bad = TestBanner.Make();
            TestBanner.Put(bad, at, width, value + 1);
            var covers = Covers();
            server.Routes.Clear();
            ServeCovers(WithBanner(file: bad));
            Assert.Equal(PicturesOutcome.Refused, await Update(covers));
            Assert.Null(covers.Applied);
            AssertSame(before, ReadBc());
        }
    }

    [Fact]
    public async Task RefusesBannerOfAnotherLength()
    {
        // The manifest rule refuses it before anything is fetched.
        PutOldSet();
        var before = ReadBc();
        ServeCovers(WithBanner(file: BannerFile[..^1]));
        Assert.Equal(PicturesOutcome.Refused, await UpdateCovers());
        AssertSame(before, ReadBc());
        Assert.Equal(["/art/covers.json"], server.Asked);
    }

    [Fact]
    public async Task KeepsTheBannerOfTheSet()
    {
        var set = WithBanner();
        ServeCovers(set);
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        server.Forget();
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(set, ReadBc());
        Assert.Equal(["/art/covers.json"], server.Asked);
    }

    [Fact]
    public async Task RefetchesAChangedBannerFile()
    {
        var set = WithBanner();
        ServeCovers(set);
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        Put(TestBanner.Paths[2], [1, 2, 3]);
        var covers = Covers();
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        AssertSame(set, ReadBc());
        Assert.True(BannerCheck.InPlace(ResultFolder, covers.Applied));
    }

    [Fact]
    public async Task ASetWithoutTheBannerTakesItAway()
    {
        ServeCovers(WithBanner());
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        ServeCovers();
        var covers = Covers();
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        AssertSame(Pack, ReadBc());
        Assert.False(BannerCheck.InPlace(ResultFolder, covers.Applied));
    }

    [Fact]
    public async Task NotFoundTakesTheBannerAway()
    {
        ServeCovers(WithBanner());
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        server.Routes.Clear();
        var covers = Covers();
        Assert.Equal(PicturesOutcome.None, await Update(covers));
        Assert.Empty(ReadBc());
        Assert.False(BannerCheck.InPlace(ResultFolder, covers.Applied));
    }

    // A failed update leaves the files, and no word that they are the set's.
    [Theory]
    [InlineData("offline")]
    [InlineData("refused")]
    [InlineData("busy")]
    public async Task FailedUpdateSaysNothingOfTheBanner(string how)
    {
        var set = WithBanner();
        ServeCovers(set);
        var covers = Covers();
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        Assert.NotNull(covers.Applied);

        switch (how)
        {
            case "offline":
                server.Routes["/art/covers.json"] = () => throw new HttpRequestException("no route to host");
                break;
            case "refused":
                server.Routes["/art/covers.json"] = () => Ok(Encoding.UTF8.GetBytes("<html>Sign in</html>"), "text/html");
                break;
            default:
                server.Routes["/art/covers.json"] = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                break;
        }
        Assert.NotEqual(PicturesOutcome.UpToDate, await Update(covers));
        Assert.Null(covers.Applied);
        AssertSame(set, ReadBc());
        Assert.False(BannerCheck.InPlace(ResultFolder, covers.Applied));
    }

    // What the launcher sends with the ticket: yes only after a whole update.
    [Fact]
    public async Task TheLauncherSaysYesOnlyAfterAWholeUpdate()
    {
        ServeCovers(WithBanner());
        var covers = Covers();
        Assert.False(covers.BannerInPlace(Bc));
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        Assert.True(covers.BannerInPlace(Bc));
        File.WriteAllBytes(Path.Combine(ResultFolder, Path.GetFileName(TestBanner.Paths[0])), [1]);
        Assert.False(covers.BannerInPlace(Bc));

        server.Routes["/art/covers.json"] = () => throw new HttpRequestException("no route to host");
        var failed = Covers();
        Assert.NotEqual(PicturesOutcome.UpToDate, await Update(failed));
        Assert.False(failed.BannerInPlace(Bc));
    }

    [Fact]
    public async Task ABannerNotFetchedInTimeIsNotInPlace()
    {
        ServeCovers(WithBanner());
        string route = Route(TestBanner.Paths[0], BannerFile);
        using var blocked = new SemaphoreSlim(0);
        server.Waits[route] = async cancel =>
        {
            blocked.Release();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        var covers = Covers();
        var update = covers.UpdateAsync(Bc);
        Assert.True(await blocked.WaitAsync(TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(60));
        await WaitUntil(() => clock.NextDue(TimeSpan.FromSeconds(5)) is not null);
        clock.Advance(PictureUpdater.TimeLimit - TimeSpan.FromSeconds(60));
        Assert.Equal(PicturesOutcome.Unfinished, await update);
        Assert.Null(covers.Applied);
        Assert.False(BannerCheck.InPlace(ResultFolder, covers.Applied));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardUpdateKeepsTheBanner(bool pictures)
    {
        var set = WithBanner();
        ServeCovers(set);
        var covers = Covers();
        Assert.Equal(PicturesOutcome.UpToDate, await Update(covers));
        Put("data/card/bc9999.jpg", [1]);
        if (pictures)
            ServeCards();
        Assert.Equal(pictures ? PicturesOutcome.UpToDate : PicturesOutcome.None, await UpdateCards());
        Assert.True(BannerCheck.InPlace(ResultFolder, covers.Applied));
        AssertSame(pictures ? Union(set, Cards) : set, ReadBc());
    }

    [Fact]
    public async Task CoverUpdateKeepsCardFilesBesideTheBanner()
    {
        var others = PutOthers();
        var set = WithBanner();
        ServeCovers(set);
        Assert.Equal(PicturesOutcome.UpToDate, await UpdateCovers());
        AssertSame(Union(set, others), ReadBc());
    }
}
