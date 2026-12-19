using Chaos.Sync;

namespace Chaos.Tests;

public sealed class FileGateTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "bc-gate-" + Guid.NewGuid().ToString("N"));
    readonly ManualClock clock = new();
    bool running;

    public FileGateTests() => Directory.CreateDirectory(Folder);

    public void Dispose()
    {
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    string Folder => Path.Combine(root, "profiles", "Zero");
    string Backups => Path.Combine(root, "backups");
    string DeckFile(string name) => Path.Combine(Folder, name + ".ydc");
    string Config => Path.Combine(Folder, "config.txt");

    FileGate Gate(Func<bool>? gameRunning = null) =>
        new(Folder, Backups, gameRunning ?? (() => running), clock, TimeSpan.Zero);

    FileGate Reading(Func<string, byte[]?> read) => new(Folder, Backups, () => running, clock, TimeSpan.Zero, read);

    bool InBackups(string path) => path.StartsWith(Backups, StringComparison.OrdinalIgnoreCase);

    static byte[] Deck(int main, ushort first = 0x100)
    {
        byte[] file = YdcFile.Encode(new YdcDeck([.. Enumerable.Range(first, main).Select(n => (ushort)n)], [], []));
        file[1] = 0x40;
        return file;
    }

    static string Hash(byte[] file) => YdcFile.HashOf(file)!;

    byte[] Put(string name, int main, ushort first = 0x100)
    {
        byte[] file = Deck(main, first);
        File.WriteAllBytes(DeckFile(name), file);
        return file;
    }

    string[] Stamps => Directory.Exists(Backups) ? Directory.GetDirectories(Backups).Order(StringComparer.Ordinal).ToArray() : [];

    [Fact]
    public void OverwriteBacksUpThenWritesAndReadsBack()
    {
        byte[] old = Put("kaiba", 40);
        byte[] changed = Deck(41, 0x300);
        var result = Gate().Overwrite("kaiba", changed, Hash(old));
        Assert.True(result.Done);
        Assert.Equal(Hash(changed), result.ReadBack);
        Assert.Equal(changed, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(Assert.Single(Stamps), "kaiba.ydc")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void OverwriteWithTheSameBytesWritesAndBacksUpNothing()
    {
        byte[] old = Put("kaiba", 40);
        var result = Gate().Overwrite("kaiba", old, Hash(old));
        Assert.True(result.Done);
        Assert.Empty(Stamps);
    }

    [Fact]
    public void DeleteBacksUpFirst()
    {
        byte[] old = Put("kaiba", 40);
        Assert.True(Gate().Delete("kaiba", Hash(old)).Done);
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(Assert.Single(Stamps), "kaiba.ydc")));
    }

    [Fact]
    public void OverwriteKeepsTheFilesOwnLetterCase()
    {
        byte[] old = Deck(40);
        File.WriteAllBytes(Path.Combine(Folder, "Kaiba.YDC"), old);
        Assert.True(Gate().Overwrite("kaiba", Deck(41), Hash(old)).Done);
        Assert.Equal(["Kaiba.YDC"], Directory.GetFiles(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void OverwriteDoesNothingOnHashMismatch()
    {
        byte[] file = Put("kaiba", 40);
        var result = Gate().Overwrite("kaiba", Deck(41), Hash(Deck(42)));
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Null(result.ReadBack);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void DeleteDoesNothingOnHashMismatch()
    {
        byte[] file = Put("kaiba", 40);
        Assert.Equal(GateRefusal.Mismatch, Gate().Delete("kaiba", Hash(Deck(42))).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void MissingFileIsAMismatch()
    {
        Assert.Equal(GateRefusal.Mismatch, Gate().Overwrite("kaiba", Deck(41), Hash(Deck(40))).Refusal);
        Assert.Equal(GateRefusal.Mismatch, Gate().Delete("kaiba", Hash(Deck(40))).Refusal);
        Assert.False(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public void FileThatChangesDuringTheBackupIsNotWrittenOver()
    {
        byte[] old = Put("kaiba", 40);
        byte[] later = Deck(43, 0x500);
        int calls = 0;
        var gate = Gate(() =>
        {
            if (++calls == 2)
                File.WriteAllBytes(DeckFile("kaiba"), later);
            return false;
        });
        Assert.Equal(GateRefusal.Mismatch, gate.Overwrite("kaiba", Deck(41), Hash(old)).Refusal);
        Assert.Equal(later, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void RunningRefusesOverwrite()
    {
        byte[] file = Put("kaiba", 40);
        running = true;
        Assert.Equal(GateRefusal.Running, Gate().Overwrite("kaiba", Deck(41), Hash(file)).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void RunningRefusesDelete()
    {
        byte[] file = Put("kaiba", 40);
        running = true;
        Assert.Equal(GateRefusal.Running, Gate().Delete("kaiba", Hash(file)).Refusal);
        Assert.True(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public void RunningRefusesConfig()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        running = true;
        Assert.Equal(GateRefusal.Running, Gate().SetActive("kaiba", "deck1").Refusal);
        Assert.Equal("deck1", ProfileFolder.ReadActive(Folder));
    }

    [Fact]
    public void RunningRefusesNewFile()
    {
        running = true;
        Assert.Equal(GateRefusal.Running, Gate().Create("kaiba", Deck(40)).Refusal);
        Assert.Empty(Directory.GetFileSystemEntries(Folder));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void GameStartedBeforeTheMoveRefusesNewFile()
    {
        int calls = 0;
        var gate = Gate(() => ++calls > 1);
        Assert.Equal(GateRefusal.Running, gate.Create("kaiba", Deck(40)).Refusal);
        Assert.False(File.Exists(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void GameStartedMidPassIsSeen()
    {
        byte[] file = Put("kaiba", 40);
        int calls = 0;
        var gate = Gate(() => ++calls > 1);
        Assert.Equal(GateRefusal.Running, gate.Overwrite("kaiba", Deck(41), Hash(file)).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void NewFileDoesNotReplaceARacer()
    {
        byte[] racer = Put("kaiba", 40);
        Assert.Equal(GateRefusal.Exists, Gate().Create("kaiba", Deck(41)).Refusal);
        Assert.Equal(racer, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void NewFileMakesTheCharacterFolder()
    {
        Directory.Delete(Folder);
        Assert.True(Gate().Create("kaiba", Deck(40)).Done);
        Assert.True(File.Exists(DeckFile("kaiba")));
    }

    [Fact]
    public void BackupFailureLeavesFileAlone()
    {
        byte[] file = Put("kaiba", 40);
        File.WriteAllText(Backups, "not a folder");
        Assert.Equal(GateRefusal.BackupFailed, Gate().Overwrite("kaiba", Deck(41), Hash(file)).Refusal);
        Assert.Equal(GateRefusal.BackupFailed, Gate().Delete("kaiba", Hash(file)).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void ABackupThatReadsBackWrongLeavesTheFileAlone()
    {
        byte[] file = Put("kaiba", 40);
        byte[]? Read(string path) => InBackups(path) ? [1, 2, 3] : File.ReadAllBytes(path);
        Assert.Equal(GateRefusal.BackupFailed, Reading(Read).Overwrite("kaiba", Deck(41), Hash(file)).Refusal);
        Assert.Equal(GateRefusal.BackupFailed, Reading(Read).Delete("kaiba", Hash(file)).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void AConfigBackupThatReadsBackWrongLeavesTheConfigAlone()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        var gate = Reading(path => InBackups(path) ? [1, 2, 3] : File.ReadAllBytes(path));
        Assert.Equal(GateRefusal.BackupFailed, gate.SetActive("kaiba", "deck1").Refusal);
        Assert.Equal("deck1", ProfileFolder.ReadActive(Folder));
    }

    [Fact]
    public void AFileThatReadsBackWrongIsNotCalledWritten()
    {
        byte[] old = Put("kaiba", 40);
        var gate = Reading(path => InBackups(path) ? File.ReadAllBytes(path) : old);
        Assert.Equal(GateRefusal.ReadBack, gate.Overwrite("kaiba", Deck(41, 0x300), Hash(old)).Refusal);
        Assert.Equal(GateRefusal.ReadBack, gate.Create("joey", Deck(40, 0x900)).Refusal);
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        Assert.Equal(GateRefusal.ReadBack, Reading(path => InBackups(path) ? File.ReadAllBytes(path) : ProfileFolder.ConfigBytes("deck1"))
                                               .SetActive("kaiba", "deck1").Refusal);
    }

    [Fact]
    public void ReadOnlyFileLeftAlone()
    {
        byte[] file = Put("kaiba", 40);
        File.SetAttributes(DeckFile("kaiba"), FileAttributes.ReadOnly);
        Assert.Equal(GateRefusal.ReadOnly, Gate().Overwrite("kaiba", Deck(41), Hash(file)).Refusal);
        Assert.Equal(GateRefusal.ReadOnly, Gate().Delete("kaiba", Hash(file)).Refusal);
        Assert.Equal(file, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.Empty(Stamps);
        Assert.True((File.GetAttributes(DeckFile("kaiba")) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public void ReadOnlyConfigLeftAlone()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        File.SetAttributes(Config, FileAttributes.ReadOnly);
        Assert.Equal(GateRefusal.ReadOnly, Gate().SetActive("kaiba", "deck1").Refusal);
        Assert.Equal("deck1", ProfileFolder.ReadActive(Folder));
    }

    [Theory]
    [InlineData("..\\x")]
    [InlineData("a/b")]
    [InlineData("C:x")]
    [InlineData("x:s")]
    [InlineData("con")]
    [InlineData("toolongname")]
    [InlineData("")]
    public void NothingWrittenOutsideCharacterFolder(string name)
    {
        string outside = Path.Combine(root, "profiles", "x.ydc");
        byte[] file = Deck(40);
        Assert.Equal(GateRefusal.NotAllowed, Gate().Create(name, file).Refusal);
        Assert.Equal(GateRefusal.NotAllowed, Gate().Overwrite(name, file, Hash(file)).Refusal);
        Assert.Equal(GateRefusal.NotAllowed, Gate().Delete(name, Hash(file)).Refusal);
        Assert.Equal(GateRefusal.NotAllowed, Gate().SetActive(name, null).Refusal);
        Assert.False(File.Exists(outside));
        Assert.Empty(Directory.GetFiles(Folder));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void FolderThatIsALinkIsNotWrittenTo()
    {
        string target = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(target);
        string link = Path.Combine(root, "profiles", "Link");
        Assert.True(Junction.Make(link, target));
        try
        {
            var gate = new FileGate(link, Backups, () => false, clock, TimeSpan.Zero);
            Assert.Equal(GateRefusal.NotAllowed, gate.Create("kaiba", Deck(40)).Refusal);
            Assert.Empty(Directory.GetFiles(target));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void SharingErrorIsReportedPerFileAndTheNextFileGoesOn()
    {
        byte[] held = Put("kaiba", 40);
        byte[] free = Put("joey", 40, 0x400);
        using (new FileStream(DeckFile("kaiba"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var gate = Gate();
            Assert.Equal(GateRefusal.Locked, gate.Overwrite("kaiba", Deck(41), Hash(held)).Refusal);
            Assert.True(gate.Overwrite("joey", Deck(41, 0x400), Hash(free)).Done);
            Assert.Equal(GateRefusal.Locked, gate.Delete("kaiba", Hash(held)).Refusal);
        }
        Assert.Equal(held, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void SharingErrorThatPassesIsRetried()
    {
        byte[] held = Put("kaiba", 40);
        using var hold = new FileStream(DeckFile("kaiba"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var waits = new List<TimeSpan>();
        var gate = new FileGate(Folder, Backups, () => false, clock, TimeSpan.FromMilliseconds(100), pause: wait =>
        {
            waits.Add(wait);
            hold.Dispose();
        });
        Assert.True(gate.Overwrite("kaiba", Deck(41), Hash(held)).Done);
        Assert.Equal([TimeSpan.FromMilliseconds(100)], waits);
        Assert.Equal(Deck(41), File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void SharingErrorThatStaysIsGivenUpOnAfterFiveTries()
    {
        byte[] held = Put("kaiba", 40);
        using var hold = new FileStream(DeckFile("kaiba"), FileMode.Open, FileAccess.Read, FileShare.Read);
        int waits = 0;
        var gate = new FileGate(Folder, Backups, () => false, clock, TimeSpan.Zero, pause: _ => waits++);
        Assert.Equal(GateRefusal.Locked, gate.Overwrite("kaiba", Deck(41), Hash(held)).Refusal);
        Assert.Equal(FileGate.Retries - 1, waits);
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

    // What happens while a gate waits to try again: the other side writes, the game starts, the file is let go.
    static Action<TimeSpan> Meanwhile(FileStream hold, byte[]? content, bool release, Action? then = null)
    {
        bool done = false;
        return _ =>
        {
            if (done)
                return;
            done = true;
            if (content is not null)
            {
                hold.SetLength(0);
                hold.Write(content);
                hold.Flush();
            }
            then?.Invoke();
            if (release)
                hold.Dispose();
        };
    }

    FileGate Patient(Action<TimeSpan> pause, Func<bool>? gameRunning = null) =>
        new(Folder, Backups, gameRunning ?? (() => false), clock, TimeSpan.Zero, pause: pause);

    [Fact]
    public void AFileChangedWhileTheOverwriteWaitsIsKept()
    {
        byte[] held = Put("kaiba", 40);
        byte[] theirs = Deck(43, 0x500);
        using var hold = Hold(DeckFile("kaiba"));
        var result = Patient(Meanwhile(hold, theirs, release: true)).Overwrite("kaiba", Deck(41), Hash(held));
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Equal(theirs, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void AFileChangedWhileTheDeleteWaitsIsKept()
    {
        byte[] held = Put("kaiba", 40);
        byte[] theirs = Deck(43, 0x500);
        using var hold = Hold(DeckFile("kaiba"));
        var result = Patient(Meanwhile(hold, theirs, release: true)).Delete("kaiba", Hash(held));
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Equal(theirs, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void AGameStartedWhileTheOverwriteWaitsKeepsTheFile()
    {
        byte[] held = Put("kaiba", 40);
        bool started = false;
        using var hold = Hold(DeckFile("kaiba"));
        var result = Patient(Meanwhile(hold, null, release: false, () => started = true), () => started)
            .Overwrite("kaiba", Deck(41), Hash(held));
        hold.Dispose();
        Assert.Equal(GateRefusal.Running, result.Refusal);
        Assert.Equal(held, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void AGameStartedWhileTheDeleteWaitsKeepsTheFile()
    {
        byte[] held = Put("kaiba", 40);
        bool started = false;
        using var hold = Hold(DeckFile("kaiba"));
        var result = Patient(Meanwhile(hold, null, release: false, () => started = true), () => started)
            .Delete("kaiba", Hash(held));
        hold.Dispose();
        Assert.Equal(GateRefusal.Running, result.Refusal);
        Assert.Equal(held, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void AGameStartedAfterTheReadKeepsTheFileOnOverwrite()
    {
        byte[] held = Put("kaiba", 40);
        int calls = 0;
        var result = new FileGate(Folder, Backups, () => ++calls >= 3, clock, TimeSpan.Zero).Overwrite("kaiba", Deck(41), Hash(held));
        Assert.Equal(GateRefusal.Running, result.Refusal);
        Assert.Equal(held, File.ReadAllBytes(DeckFile("kaiba")));
        Assert.False(File.Exists(DeckFile("kaiba") + ".new"));
    }

    [Fact]
    public void AGameStartedAfterTheReadKeepsTheFileOnDelete()
    {
        byte[] held = Put("kaiba", 40);
        int calls = 0;
        var result = new FileGate(Folder, Backups, () => ++calls >= 3, clock, TimeSpan.Zero).Delete("kaiba", Hash(held));
        Assert.Equal(GateRefusal.Running, result.Refusal);
        Assert.Equal(held, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void AGameStartedAfterTheReadKeepsTheConfigOnSetActive()
    {
        byte[] old = "deck1\r\n"u8.ToArray();
        File.WriteAllBytes(Config, old);
        int calls = 0;
        var result = new FileGate(Folder, Backups, () => ++calls >= 3, clock, TimeSpan.Zero).SetActive("kaiba", "deck1");
        Assert.Equal(GateRefusal.Running, result.Refusal);
        Assert.Equal(old, File.ReadAllBytes(Config));
    }

    [Fact]
    public void AConfigChangedWhileTheActiveDeckWaitsIsKept()
    {
        File.WriteAllBytes(Config, "deck1\r\n"u8.ToArray());
        byte[] theirs = "joey\r\n"u8.ToArray();
        using var hold = Hold(Config);
        var result = Patient(Meanwhile(hold, theirs, release: true)).SetActive("kaiba", "deck1");
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Equal(theirs, File.ReadAllBytes(Config));
    }

    [Fact]
    public void AFileChangedJustBeforeTheMoveIsKept()
    {
        byte[] held = Put("kaiba", 40);
        byte[] theirs = Deck(43, 0x500);
        int looks = 0;
        var result = Gate(() =>
        {
            if (++looks == 2)
                File.WriteAllBytes(DeckFile("kaiba"), theirs);
            return false;
        }).Overwrite("kaiba", Deck(41), Hash(held));
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Equal(theirs, File.ReadAllBytes(DeckFile("kaiba")));
    }

    [Fact]
    public void AConfigChangedJustBeforeTheMoveIsKept()
    {
        File.WriteAllBytes(Config, "deck1\r\n"u8.ToArray());
        byte[] theirs = "joey\r\n"u8.ToArray();
        int looks = 0;
        var result = Gate(() =>
        {
            if (++looks == 2)
                File.WriteAllBytes(Config, theirs);
            return false;
        }).SetActive("kaiba", "deck1");
        Assert.Equal(GateRefusal.Mismatch, result.Refusal);
        Assert.Equal(theirs, File.ReadAllBytes(Config));
    }

    [Fact]
    public void TwoBackupsOfOneNameDoNotCollide()
    {
        byte[] first = Put("kaiba", 40);
        byte[] second = Deck(41);
        var gate = Gate();
        Assert.True(gate.Overwrite("kaiba", second, Hash(first)).Done);
        Assert.True(gate.Overwrite("kaiba", Deck(42), Hash(second)).Done);
        string stamp = Assert.Single(Stamps);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(stamp, "kaiba.ydc")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(stamp, "kaiba-2.ydc")));
    }

    [Fact]
    public void TwoPassesInOneSecondKeepSeparateStamps()
    {
        byte[] first = Put("kaiba", 40);
        byte[] second = Deck(41);
        Assert.True(Gate().Overwrite("kaiba", second, Hash(first)).Done);
        Assert.True(Gate().Overwrite("kaiba", Deck(42), Hash(second)).Done);
        Assert.Equal(2, Stamps.Length);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(Stamps[0], "kaiba.ydc")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(Stamps[1], "kaiba.ydc")));
    }

    [Fact]
    public void ConfigIsBackedUpAndWrittenWithCrLf()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        var result = Gate().SetActive("kaiba", "deck1");
        Assert.True(result.Done);
        Assert.Equal("kaiba", result.ReadBack);
        Assert.Equal("kaiba\r\n"u8.ToArray(), File.ReadAllBytes(Config));
        Assert.Equal("deck1\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Assert.Single(Stamps), "config.txt")));
    }

    [Fact]
    public void ConfigWithoutAFileNeedsNoName()
    {
        Assert.Equal(GateRefusal.Mismatch, Gate().SetActive("kaiba", "deck1").Refusal);
        Assert.True(Gate().SetActive("kaiba", null).Done);
        Assert.Equal("kaiba\r\n"u8.ToArray(), File.ReadAllBytes(Config));
        Assert.Empty(Stamps);
    }

    [Fact]
    public void ConfigOtherThanExpectedIsLeftAlone()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("joey"));
        Assert.Equal(GateRefusal.Mismatch, Gate().SetActive("kaiba", "deck1").Refusal);
        Assert.Equal("joey", ProfileFolder.ReadActive(Folder));
    }

    [Fact]
    public void ConfigIsNeverEmpty()
    {
        File.WriteAllBytes(Config, ProfileFolder.ConfigBytes("deck1"));
        Assert.Equal(GateRefusal.NotAllowed, Gate().SetActive("", "deck1").Refusal);
        Assert.Equal("deck1", ProfileFolder.ReadActive(Folder));
    }

    [Fact]
    public void StrayNewFilesRemoved()
    {
        File.WriteAllBytes(DeckFile("kaiba") + ".new", [1]);
        File.WriteAllBytes(Config + ".new", [1]);
        File.WriteAllBytes(Path.Combine(Folder, "Joey.YDC.NEW"), [1]);
        File.WriteAllBytes(Path.Combine(Folder, "my deck.ydc.new"), [1]);
        File.WriteAllBytes(Path.Combine(Folder, "notes.txt.new"), [1]);
        byte[] real = Put("deck1", 40);
        Gate().RemoveStrays();
        Assert.Equal(["deck1.ydc", "my deck.ydc.new", "notes.txt.new"], Directory.GetFiles(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(real, File.ReadAllBytes(DeckFile("deck1")));
    }

    [Fact]
    public void StraysStayWhileTheGameRuns()
    {
        File.WriteAllBytes(DeckFile("kaiba") + ".new", [1]);
        running = true;
        Gate().RemoveStrays();
        Assert.True(File.Exists(DeckFile("kaiba") + ".new"));
    }

    static void Stamp(string backups, string name) => Directory.CreateDirectory(Path.Combine(backups, name));

    [Fact]
    public void OldBackupsPrunedButFiveKept()
    {
        for (int day = 1; day <= 8; day++)
            Stamp(Backups, $"202609{day:00}-120000");
        FileGate.Prune(Backups, clock.GetUtcNow());
        Assert.Equal(["20260904-120000", "20260905-120000", "20260906-120000", "20260907-120000", "20260908-120000"],
                     Stamps.Select(Path.GetFileName));
    }

    [Fact]
    public void RecentBackupsAreKeptWhateverTheirNumber()
    {
        for (int day = 1; day <= 3; day++)
            Stamp(Backups, $"202609{day:00}-120000");
        for (int day = 1; day <= 7; day++)
            Stamp(Backups, $"2026101{day}-120000");
        FileGate.Prune(Backups, clock.GetUtcNow());
        Assert.Equal(7, Stamps.Length);
        Assert.DoesNotContain(Stamps.Select(Path.GetFileName), name => name!.StartsWith("202609", StringComparison.Ordinal));
    }

    [Fact]
    public void OldStampsAmongTheNewestFiveStay()
    {
        Stamp(Backups, "20260901-120000");
        Stamp(Backups, "20260902-120000");
        Stamp(Backups, "20261011-120000");
        FileGate.Prune(Backups, clock.GetUtcNow());
        Assert.Equal(3, Stamps.Length);
    }

    [Fact]
    public void FutureStampsNotPruned()
    {
        for (int day = 1; day <= 8; day++)
            Stamp(Backups, $"202609{day:00}-120000");
        Stamp(Backups, "20270101-120000");
        FileGate.Prune(Backups, clock.GetUtcNow());
        Assert.Equal(9, Stamps.Length);
    }

    [Fact]
    public void OtherFoldersInTheBackupsAreLeftAlone()
    {
        for (int day = 1; day <= 8; day++)
            Stamp(Backups, $"202609{day:00}-120000");
        Stamp(Backups, "mine");
        FileGate.Prune(Backups, clock.GetUtcNow());
        Assert.Contains(Stamps.Select(Path.GetFileName), name => name == "mine");
        Assert.Equal(6, Stamps.Length);
    }

    [Fact]
    public void StampsKeepTheirOrderWhenTheSecondIsTaken()
    {
        string first = FileGate.Stamp(Backups, clock.GetUtcNow());
        string second = FileGate.Stamp(Backups, clock.GetUtcNow());
        Assert.NotEqual(first, second);
        Assert.Equal(second, Stamps[1]);
    }
}
